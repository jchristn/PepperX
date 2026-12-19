namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.Helpers;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for HyperLogLog (<see cref="IHyperLogLogEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryHyperLogLogOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryHyperLogLogOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IHyperLogLogEngine.HyperLogLogAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> HyperLogLogAddAsync(DataTypeContext context, HyperLogLogAddRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = l.Container!;
                MemoryEntry? existing;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, request.Key, out existing);
                byte[] hll;
                int updated = 0;
                if (value == null)
                {
                    hll = HyperLogLog.Create();
                    updated++;
                }
                else
                {
                    hll = ValidCopy(value);
                }

                for (int i = 0; i < request.Elements.Count; i++)
                {
                    int changed = HyperLogLog.Add(ref hll, request.Elements[i]);
                    if (changed < 0) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                    updated += changed;
                }

                if (updated > 0)
                {
                    HyperLogLog.InvalidateCache(hll);
                    MemoryStringHelpers.CheckLength(_Core, hll.Length);
                    DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                    MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, hll, expires, false, ValueEncodingHints.HyperLogLog);
                    _Core.PublishWritten(container, entry, "pfadd");
                    result.Value = true;
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHyperLogLogEngine.HyperLogLogCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> HyperLogLogCountAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            if (request.Keys.Count == 1)
            {
                string key = request.Keys[0];
                using (MemoryKeyLock l = await _Core.LockKeyAsync(context, key, false, token).ConfigureAwait(false))
                {
                    MemoryEntry? entry;
                    MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(l.Container, key, out entry);
                    _Core.Accessed(context, entry);
                    if (value == null || entry == null) return result;
                    byte[] stored = MemoryEngineCore.StringBytes(value);
                    if (!HyperLogLog.IsValid(stored)) throw new CommandException(RedisErrors.NotHyperLogLog);
                    if (HyperLogLog.IsCacheValid(stored))
                    {
                        result.Count = (long)HyperLogLog.ReadCache(stored);
                        return result;
                    }

                    bool invalid;
                    ulong card = HyperLogLog.Count(stored, out invalid);
                    if (invalid) throw new CommandException(RedisErrors.CorruptHyperLogLog);

                    // Redis writes the estimate back into the header cache (the key changes, no event).
                    byte[] updated = (byte[])stored.Clone();
                    HyperLogLog.WriteCache(updated, card);
                    MemoryStringHelpers.Store(_Core, l.Container!, entry, key, updated, entry.ExpiresUtc, false, ValueEncodingHints.HyperLogLog);
                    result.Count = (long)card;
                }

                return result;
            }

            MemoryContainer? container = _Core.FindContainer(context.Container);
            byte[] max = new byte[HyperLogLog.Registers];
            // Several keys: Redis merges them into a scratch register set and caches nothing, so the stripes are shared.
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                // A key that is named again adds nothing.
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < request.Keys.Count; i++)
                {
                    if (!seen.Add(request.Keys[i])) continue;
                    token.ThrowIfCancellationRequested();
                    MemoryEntry? entry;
                    MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(held.Shared, container, request.Keys[i], out entry);
                    _Core.Accessed(context, entry);
                    if (value == null) continue;
                    byte[] stored = MemoryEngineCore.StringBytes(value);
                    if (!HyperLogLog.IsValid(stored)) throw new CommandException(RedisErrors.NotHyperLogLog);
                    if (!HyperLogLog.Merge(max, stored)) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                }
            }

            result.Count = (long)HyperLogLog.CountRaw(max);
            return result;
        }

        /// <summary>
        /// See <see cref="IHyperLogLogEngine.HyperLogLogMergeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> HyperLogLogMergeAsync(DataTypeContext context, HyperLogLogMergeRequest request, CancellationToken token)
        {
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            List<string> keys = new List<string>(request.Sources.Count + 1);
            keys.Add(request.Destination);
            keys.AddRange(request.Sources);
            byte[] max = new byte[HyperLogLog.Registers];
            bool useDense = false;
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                // Redis merges the destination first, then every source.
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < keys.Count; i++)
                {
                    if (!seen.Add(keys[i])) continue;
                    token.ThrowIfCancellationRequested();
                    MemoryEntry? entry;
                    MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, keys[i], out entry);
                    if (value == null) continue;
                    byte[] stored = MemoryEngineCore.StringBytes(value);
                    if (!HyperLogLog.IsValid(stored)) throw new CommandException(RedisErrors.NotHyperLogLog);
                    if (stored[4] == 0) useDense = true;
                    if (!HyperLogLog.Merge(max, stored)) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                }

                MemoryEntry? existing;
                MemoryStringValue? current = _Core.Lookup<MemoryStringValue>(container, request.Destination, out existing);
                byte[] hll = current != null ? (byte[])MemoryEngineCore.StringBytes(current).Clone() : HyperLogLog.Create();
                if (!HyperLogLog.StoreMerged(ref hll, max, useDense)) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                MemoryStringHelpers.CheckLength(_Core, hll.Length);
                DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                MemoryEntry written = MemoryStringHelpers.Store(_Core, container, existing, request.Destination, hll, expires, false, ValueEncodingHints.HyperLogLog);
                _Core.PublishWritten(container, written, "pfadd");
            }

            return new OkResult();
        }

        #endregion

        #region Private-Methods

        private static byte[] ValidCopy(MemoryStringValue value)
        {
            byte[] stored = MemoryEngineCore.StringBytes(value);
            if (!HyperLogLog.IsValid(stored)) throw new CommandException(RedisErrors.NotHyperLogLog);
            return (byte[])stored.Clone();
        }

        #endregion
    }
}
