namespace PepperX.Core.Database.Postgresql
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
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Bit operations of the Durable engine. Bitmaps are string values; writes rewrite the string inside the key
    /// lock.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Bits

        /// <inheritdoc/>
        public Task<BitValueResult> BitSetAsync(DataTypeContext context, BitSetRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                byte[] value = await GrowForBitsAsync(s, context, e, request.Offset, token).ConfigureAwait(false);
                int old = RedisBitOperations.SetBit(value, request.Offset, request.Value);
                await WriteInPlaceAsync(s, context, request.Key, e, value, e == null ? null : ValueEncodingHints.RawString, "setbit", token).ConfigureAwait(false);
                return new BitValueResult { Bit = old };
            }, token);
        }

        /// <inheritdoc/>
        public Task<BitValueResult> BitGetAsync(DataTypeContext context, BitGetRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                byte[]? value = await ReadBitsAsync(s, context, request.Key, token).ConfigureAwait(false);
                return new BitValueResult { Bit = value == null ? 0 : RedisBitOperations.GetBit(value, request.Offset) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> BitCountAsync(DataTypeContext context, BitCountRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                byte[]? value = await ReadBitsAsync(s, context, request.Key, token).ConfigureAwait(false);
                if (value == null) return new CountResult();
                long count = request.Start.HasValue
                    ? RedisBitOperations.BitCount(value, request.Start.Value, request.End ?? -1, request.BitUnit)
                    : RedisBitOperations.BitCount(value);
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> BitPositionAsync(DataTypeContext context, BitPositionRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                byte[]? value = await ReadBitsAsync(s, context, request.Key, token).ConfigureAwait(false);
                // A missing key is an empty string of zeros: the first clear bit is 0, there is no set bit.
                if (value == null) return new CountResult { Count = request.Bit == 1 ? -1 : 0 };
                return new CountResult { Count = RedisBitOperations.BitPos(value, request.Bit, request.Start, request.End, request.BitUnit) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> BitOperationAsync(DataTypeContext context, BitOperationRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                BitOpAccumulator combined = new BitOpAccumulator(request.Operation);
                foreach (KeyValuePair<string, int> source in BitOpAccumulator.Plan(request.Operation, request.Sources))
                {
                    token.ThrowIfCancellationRequested();
                    long held = CommandBudget.Held;
                    byte[] value = await ReadBitsAsync(s, context, source.Key, token).ConfigureAwait(false) ?? Array.Empty<byte>();
                    held = CommandBudget.Held - held;
                    combined.Add(value, source.Value);
                    CommandBudget.Release(held);
                }
                byte[] result = combined.Finish();
                if (result.Length == 0)
                {
                    await s.DeleteKeyAsync(context.Container, request.Destination, true, token).ConfigureAwait(false);
                    return new CountResult();
                }
                if (result.LongLength > MaxStringBytes) throw new CommandException(RedisErrors.StringTooLong);
                DateTime? expires = s.DefaultExpiry(await s.RequireContainerAsync(context.Container, token).ConfigureAwait(false));
                await s.WriteStringAsync(context.Container, request.Destination, result, expires, null, null, "set", token).ConfigureAwait(false);
                return new CountResult { Count = result.LongLength };
            }, token);
        }

        /// <inheritdoc/>
        public Task<BitFieldResult> BitFieldAsync(DataTypeContext context, BitFieldRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                bool writes = false;
                ulong highest = 0;
                foreach (BitFieldSubcommand op in request.Operations)
                {
                    if (op.Kind == BitFieldOpKindEnum.Get) continue;
                    writes = true;
                    ulong last = op.Offset + (ulong)op.Type.Bits - 1;
                    if (last > highest) highest = last;
                }

                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                byte[] value;
                if (writes) value = await GrowForBitsAsync(s, context, e, (long)highest, token).ConfigureAwait(false);
                else value = e == null ? Array.Empty<byte>() : await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);

                BitFieldResult result = new BitFieldResult();
                foreach (BitFieldSubcommand op in request.Operations)
                {
                    int bits = op.Type.Bits;
                    if (op.Kind == BitFieldOpKindEnum.Get)
                    {
                        result.Values.Add(op.Type.Signed ? BitFieldOperation.GetSigned(value, op.Offset, bits) : (long)BitFieldOperation.GetUnsigned(value, op.Offset, bits));
                        continue;
                    }

                    bool isSet = op.Kind == BitFieldOpKindEnum.Set;
                    if (op.Type.Signed)
                    {
                        long old = BitFieldOperation.GetSigned(value, op.Offset, bits);
                        long wrapped;
                        int overflow = isSet
                            ? BitFieldOperation.CheckSignedOverflow(op.Value, 0, bits, op.Overflow, out wrapped)
                            : BitFieldOperation.CheckSignedOverflow(old, op.Value, bits, op.Overflow, out wrapped);
                        if (overflow != 0 && op.Overflow == BitFieldOverflowEnum.Fail)
                        {
                            result.Values.Add(null);
                            continue;
                        }
                        long next = overflow != 0 ? wrapped : (isSet ? op.Value : unchecked(old + op.Value));
                        BitFieldOperation.Set(value, op.Offset, bits, unchecked((ulong)next));
                        result.Values.Add(isSet ? old : next);
                    }
                    else
                    {
                        ulong old = BitFieldOperation.GetUnsigned(value, op.Offset, bits);
                        ulong wrapped;
                        int overflow = isSet
                            ? BitFieldOperation.CheckUnsignedOverflow(unchecked((ulong)op.Value), 0, bits, op.Overflow, out wrapped)
                            : BitFieldOperation.CheckUnsignedOverflow(old, op.Value, bits, op.Overflow, out wrapped);
                        if (overflow != 0 && op.Overflow == BitFieldOverflowEnum.Fail)
                        {
                            result.Values.Add(null);
                            continue;
                        }
                        ulong next = overflow != 0 ? wrapped : (isSet ? unchecked((ulong)op.Value) : unchecked(old + (ulong)op.Value));
                        if (bits < 64) next &= (1UL << bits) - 1;
                        BitFieldOperation.Set(value, op.Offset, bits, next);
                        result.Values.Add(isSet ? (long)old : (long)next);
                    }
                }

                // A write subcommand grows (or creates) the string even when FAIL skipped every change, as in Redis.
                if (writes) await WriteInPlaceAsync(s, context, request.Key, e, value, e == null ? null : ValueEncodingHints.RawString, "setbit", token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<BitOffsetsResult> BitRangeIntArrayAsync(DataTypeContext context, BitRangeIntArrayRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                BitOffsetsResult result = new BitOffsetsResult();
                byte[]? value = await ReadBitsAsync(s, context, request.Key, token).ConfigureAwait(false);
                if (value == null || value.Length == 0) return result;

                long total = request.BitUnit ? (long)value.Length * 8 : value.Length;
                long start = request.Start;
                long end = request.End;
                if (start < 0 && end < 0 && start > end) return result;
                if (start < 0) start = total + start;
                if (end < 0) end = total + end;
                if (start < 0) start = 0;
                if (end < 0) end = 0;
                if (end >= total) end = total - 1;
                if (start > end) return result;
                if (!request.BitUnit)
                {
                    start *= 8;
                    end = end * 8 + 7;
                }

                int want = request.Zeros ? 0 : 1;
                for (long bit = start; bit <= end; bit++)
                {
                    CommandBudget.Check(bit, token);
                    // In BYTE units Redis finishes the byte of the last match before stopping.
                    if (request.Limit.HasValue && result.Offsets.Count >= request.Limit.Value && (request.BitUnit || (bit & 7) == 0)) break;
                    // Skip whole bytes that cannot match.
                    if ((bit & 7) == 0 && bit + 7 <= end)
                    {
                        byte b = value[bit >> 3];
                        if ((want == 1 && b == 0) || (want == 0 && b == 0xFF))
                        {
                            bit += 7;
                            continue;
                        }
                    }
                    if (RedisBitOperations.GetBit(value, bit) == want)
                    {
                        result.Offsets.Add(bit);
                        CommandBudget.Grow(result.Offsets.Count, 2 * sizeof(long), token);
                    }
                }
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-Bits

        /// <summary>
        /// A string's bytes for a bit read, or null when missing (WRONGTYPE for another type).
        /// </summary>
        private static async Task<byte[]?> ReadBitsAsync(PostgresqlEngineSession s, DataTypeContext context, string key, CancellationToken token)
        {
            Extent? e = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.String, token).ConfigureAwait(false);
            if (e == null) return null;
            return await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Redis <c>lookupStringForBitCommand</c>: the string's bytes (a copy) grown with zeros to hold the bit at
        /// <paramref name="maxBit"/>.
        /// </summary>
        private async Task<byte[]> GrowForBitsAsync(PostgresqlEngineSession s, DataTypeContext context, Extent? e, long maxBit, CancellationToken token)
        {
            long needed = (maxBit >> 3) + 1;
            if (needed > MaxStringBytes) throw new CommandException(RedisErrors.StringTooLong);
            byte[] current = e == null ? Array.Empty<byte>() : await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
            s.RequireMemory(Math.Max(current.LongLength, needed));
            byte[] value = new byte[Math.Max(current.LongLength, needed)];
            Buffer.BlockCopy(current, 0, value, 0, current.Length);
            return value;
        }

        #endregion
    }
}
