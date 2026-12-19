namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for bitmaps and bitfields (<see cref="IBitEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryBitOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryBitOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IBitEngine.BitSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BitValueResult> BitSetAsync(DataTypeContext context, BitSetRequest request, CancellationToken token)
        {
            BitValueResult result = new BitValueResult();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = l.Container!;
                MemoryEntry? existing;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, request.Key, out existing);
                long length = (request.Offset >> 3) + 1;
                MemoryStringHelpers.CheckLength(_Core, length);
                byte[] bytes = MemoryStringHelpers.CopyGrown(value, length);
                result.Bit = RedisBitOperations.SetBit(bytes, request.Offset, request.Value);
                DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, bytes, expires, true);
                _Core.PublishWritten(container, entry, "setbit");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BitValueResult> BitGetAsync(DataTypeContext context, BitGetRequest request, CancellationToken token)
        {
            BitValueResult result = new BitValueResult();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                long position = request.Offset >> 3;
                if (value == null || value.Payload == null || position >= value.Length) return result;
                Span<byte> one = stackalloc byte[1];
                value.Payload.Read(position, one);
                result.Bit = (one[0] >> (7 - (int)(request.Offset & 7))) & 1;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> BitCountAsync(DataTypeContext context, BitCountRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value == null) return result;
                byte[] bytes = MemoryEngineCore.StringBytes(value);
                if (request.Start.HasValue)
                    result.Count = RedisBitOperations.BitCount(bytes, request.Start.Value, request.End ?? -1, request.BitUnit);
                else
                    result.Count = RedisBitOperations.BitCount(bytes);
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitPositionAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> BitPositionAsync(DataTypeContext context, BitPositionRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value == null)
                {
                    result.Count = request.Bit != 0 ? -1 : 0;
                    return result;
                }

                byte[] bytes = MemoryEngineCore.StringBytes(value);
                result.Count = RedisBitOperations.BitPos(bytes, request.Bit, request.Start, request.End, request.BitUnit);
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitOperationAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> BitOperationAsync(DataTypeContext context, BitOperationRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            List<string> keys = new List<string>(request.Sources.Count + 1);
            keys.Add(request.Destination);
            keys.AddRange(request.Sources);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                BitOpAccumulator combined = new BitOpAccumulator(request.Operation);
                foreach (KeyValuePair<string, int> source in BitOpAccumulator.Plan(request.Operation, request.Sources))
                {
                    token.ThrowIfCancellationRequested();
                    MemoryEntry? entry;
                    MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, source.Key, out entry);
                    _Core.Accessed(context, entry);
                    long bytes = CommandBudget.Held;
                    byte[] content = value != null ? MemoryEngineCore.StringBytes(value) : Array.Empty<byte>();
                    bytes = CommandBudget.Held - bytes;
                    combined.Add(content, source.Value);
                    CommandBudget.Release(bytes);
                }

                byte[] output = combined.Finish();
                MemoryEntry? destination = _Core.Lookup(container, request.Destination);
                if (output.Length > 0)
                {
                    MemoryStringHelpers.CheckLength(_Core, output.Length);
                    MemoryEntry written = MemoryStringHelpers.Store(_Core, container, destination, request.Destination, output, _Core.DefaultExpiry(container), true, null, true);
                    _Core.PublishWritten(container, written, "set");
                }
                else if (destination != null)
                {
                    if (_Core.Remove(container, destination)) _Core.PublishDeleted(container, destination, "del");
                }

                result.Count = output.Length;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitFieldAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BitFieldResult> BitFieldAsync(DataTypeContext context, BitFieldRequest request, CancellationToken token)
        {
            BitFieldResult result = new BitFieldResult();
            result.Values = new List<long?>(request.Operations.Count);
            bool hasWrite = false;
            long needed = 0;
            for (int i = 0; i < request.Operations.Count; i++)
            {
                BitFieldSubcommand op = request.Operations[i];
                if (op.Kind == BitFieldOpKindEnum.Get) continue;
                hasWrite = true;
                long bytes = (long)((op.Offset + (ulong)op.Type.Bits - 1) >> 3) + 1;
                if (bytes > needed) needed = bytes;
            }

            // BITFIELD with GET subcommands only (and BITFIELD_RO) changes nothing: the stripe is shared.
            ValueTask<MemoryKeyLock> locking = hasWrite ? _Core.LockKeyAsync(context, request.Key, true, token) : _Core.LockKeyReadAsync(context, request.Key, token);
            using (MemoryKeyLock l = await locking.ConfigureAwait(false))
            {
                MemoryEntry? existing;
                MemoryStringValue? value = hasWrite
                    ? _Core.Lookup<MemoryStringValue>(l.Container, request.Key, out existing)
                    : _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out existing);
                byte[] bytes;
                if (hasWrite)
                {
                    MemoryStringHelpers.CheckLength(_Core, needed);
                    bytes = MemoryStringHelpers.CopyGrown(value, needed);
                }
                else
                {
                    _Core.Accessed(context, existing);
                    bytes = value != null ? MemoryEngineCore.StringBytes(value) : Array.Empty<byte>();
                }

                int changes = 0;
                for (int i = 0; i < request.Operations.Count; i++)
                {
                    BitFieldSubcommand op = request.Operations[i];
                    if (op.Kind == BitFieldOpKindEnum.Get)
                    {
                        if (op.Type.Signed) result.Values.Add(BitFieldOperation.GetSigned(bytes, op.Offset, op.Type.Bits));
                        else result.Values.Add(unchecked((long)BitFieldOperation.GetUnsigned(bytes, op.Offset, op.Type.Bits)));
                        continue;
                    }

                    long? reply = op.Type.Signed ? WriteSigned(bytes, op) : WriteUnsigned(bytes, op);
                    result.Values.Add(reply);
                    if (reply.HasValue) changes++;
                }

                if (hasWrite && (changes > 0 || existing == null || value == null || bytes.Length != value.Length))
                {
                    MemoryContainer container = l.Container!;
                    DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                    MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, bytes, expires, true);
                    if (changes > 0) _Core.PublishWritten(container, entry, "setbit");
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitRangeIntArrayAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BitOffsetsResult> BitRangeIntArrayAsync(DataTypeContext context, BitRangeIntArrayRequest request, CancellationToken token)
        {
            BitOffsetsResult result = new BitOffsetsResult();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value == null || value.Length == 0) return result;
                if (request.Limit.HasValue && request.Limit.Value <= 0) return result;

                byte[] bytes = MemoryEngineCore.StringBytes(value);
                long total = request.BitUnit ? (long)bytes.Length << 3 : bytes.Length;
                long start = request.Start;
                long end = request.End;
                if (start < 0 && end < 0 && start > end) return result;
                if (start < 0) start = total + start;
                if (end < 0) end = total + end;
                if (start < 0) start = 0;
                if (end < 0) end = 0;
                if (end >= total) end = total - 1;
                if (start > end) return result;

                long firstBit = request.BitUnit ? start : start << 3;
                long lastBit = request.BitUnit ? end : (end << 3) + 7;
                long limit = request.Limit ?? Int64.MaxValue;
                int want = request.Zeros ? 0 : 1;
                byte skip = request.Zeros ? (byte)0xFF : (byte)0x00;
                long bit = firstBit;
                // In BYTE units Redis finishes the byte of the last match before stopping.
                while (bit <= lastBit && (result.Offsets.Count < limit || (!request.BitUnit && (bit & 7) != 0)))
                {
                    CommandBudget.Check(bit, token);
                    int b = bytes[bit >> 3];
                    if ((bit & 7) == 0 && b == skip && bit + 7 <= lastBit)
                    {
                        bit += 8;
                        continue;
                    }

                    if (((b >> (7 - (int)(bit & 7))) & 1) == want)
                    {
                        result.Offsets.Add(bit);
                        CommandBudget.Grow(result.Offsets.Count, 2 * sizeof(long), token);
                    }
                    bit++;
                }
            }

            return result;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Redis's signed <c>SET</c> or <c>INCRBY</c> subcommand: the reply, or null when <c>OVERFLOW FAIL</c> refused it.
        /// </summary>
        private static long? WriteSigned(byte[] bytes, BitFieldSubcommand op)
        {
            int bits = op.Type.Bits;
            long oldValue = BitFieldOperation.GetSigned(bytes, op.Offset, bits);
            long wrapped;
            long newValue;
            long reply;
            int overflow;
            if (op.Kind == BitFieldOpKindEnum.IncrBy)
            {
                overflow = BitFieldOperation.CheckSignedOverflow(oldValue, op.Value, bits, op.Overflow, out wrapped);
                newValue = overflow != 0 ? wrapped : unchecked(oldValue + op.Value);
                reply = newValue;
            }
            else
            {
                newValue = op.Value;
                overflow = BitFieldOperation.CheckSignedOverflow(newValue, 0, bits, op.Overflow, out wrapped);
                if (overflow != 0) newValue = wrapped;
                reply = oldValue;
            }

            if (overflow != 0 && op.Overflow == BitFieldOverflowEnum.Fail) return null;
            BitFieldOperation.Set(bytes, op.Offset, bits, unchecked((ulong)newValue));
            return reply;
        }

        /// <summary>
        /// Redis's unsigned <c>SET</c> or <c>INCRBY</c> subcommand: the reply, or null when <c>OVERFLOW FAIL</c> refused
        /// it.
        /// </summary>
        private static long? WriteUnsigned(byte[] bytes, BitFieldSubcommand op)
        {
            int bits = op.Type.Bits;
            ulong oldValue = BitFieldOperation.GetUnsigned(bytes, op.Offset, bits);
            ulong wrapped;
            ulong newValue;
            long reply;
            int overflow;
            if (op.Kind == BitFieldOpKindEnum.IncrBy)
            {
                overflow = BitFieldOperation.CheckUnsignedOverflow(oldValue, op.Value, bits, op.Overflow, out wrapped);
                newValue = overflow != 0 ? wrapped : unchecked(oldValue + (ulong)op.Value);
                reply = unchecked((long)newValue);
            }
            else
            {
                newValue = unchecked((ulong)op.Value);
                overflow = BitFieldOperation.CheckUnsignedOverflow(newValue, 0, bits, op.Overflow, out wrapped);
                if (overflow != 0) newValue = wrapped;
                reply = unchecked((long)oldValue);
            }

            if (overflow != 0 && op.Overflow == BitFieldOverflowEnum.Fail) return null;
            BitFieldOperation.Set(bytes, op.Offset, bits, newValue);
            return reply;
        }

        #endregion
    }
}
