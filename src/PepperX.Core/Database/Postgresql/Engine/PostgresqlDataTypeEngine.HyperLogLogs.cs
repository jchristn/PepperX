namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// HyperLogLog operations of the Durable engine. A HyperLogLog is a string value in Redis's exact format
    /// (<see cref="HyperLogLog"/>), carrying the <c>hyperloglog</c> encoding hint.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-HyperLogLogs

        /// <inheritdoc/>
        public Task<BooleanResult> HyperLogLogAddAsync(DataTypeContext context, HyperLogLogAddRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                byte[] hll;
                bool updated = false;
                if (e == null)
                {
                    hll = HyperLogLog.Create();
                    updated = true;
                }
                else
                {
                    hll = await ReadHyperLogLogAsync(s, context, e, token).ConfigureAwait(false);
                }

                foreach (byte[] element in request.Elements)
                {
                    int changed = HyperLogLog.Add(ref hll, element);
                    if (changed < 0) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                    if (changed == 1) updated = true;
                }
                if (!updated) return new BooleanResult { Value = false };

                HyperLogLog.InvalidateCache(hll);
                await WriteInPlaceAsync(s, context, request.Key, e, hll, ValueEncodingHints.HyperLogLog, "pfadd", token).ConfigureAwait(false);
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> HyperLogLogCountAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.Keys, async s =>
            {
                if (request.Keys.Count == 1)
                {
                    Extent? e = await s.GetTypedAsync(context.Container, request.Keys[0], ValueTypeEnum.String, token).ConfigureAwait(false);
                    if (e == null) return new CountResult();
                    byte[] hll = await ReadHyperLogLogAsync(s, context, e, token).ConfigureAwait(false);
                    if (HyperLogLog.IsCacheValid(hll)) return new CountResult { Count = (long)HyperLogLog.ReadCache(hll) };

                    bool invalid;
                    ulong card = HyperLogLog.Count(hll, out invalid);
                    if (invalid) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                    // Redis writes the cached cardinality back to the key.
                    HyperLogLog.WriteCache(hll, card);
                    await WriteInPlaceAsync(s, context, request.Keys[0], e, hll, ValueEncodingHints.HyperLogLog, "", token).ConfigureAwait(false);
                    return new CountResult { Count = (long)card };
                }

                byte[] max = new byte[HyperLogLog.Registers];
                // A key that is named again adds nothing.
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                long held = CommandBudget.Held;
                foreach (string key in request.Keys)
                {
                    CommandBudget.ReleaseTo(held);
                    if (!seen.Add(key)) continue;
                    Extent? e = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.String, token).ConfigureAwait(false);
                    if (e == null) continue;
                    byte[] hll = await ReadHyperLogLogAsync(s, context, e, token).ConfigureAwait(false);
                    if (!HyperLogLog.Merge(max, hll)) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                }
                return new CountResult { Count = (long)HyperLogLog.CountRaw(max) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> HyperLogLogMergeAsync(DataTypeContext context, HyperLogLogMergeRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                byte[] max = new byte[HyperLogLog.Registers];
                bool useDense = false;
                Extent? destination = null;
                byte[]? destinationHll = null;

                // Redis merges the destination itself first, then each source.
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = -1; i < request.Sources.Count; i++)
                {
                    string key = i < 0 ? request.Destination : request.Sources[i];
                    if (!seen.Add(key)) continue;
                    Extent? e = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.String, token).ConfigureAwait(false);
                    if (e == null) continue;
                    byte[] hll = await ReadHyperLogLogAsync(s, context, e, token).ConfigureAwait(false);
                    if (i < 0)
                    {
                        destination = e;
                        destinationHll = hll;
                    }
                    if (hll[4] == 0) useDense = true;
                    if (!HyperLogLog.Merge(max, hll)) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                    if (i >= 0) CommandBudget.Release(hll.Length);
                }

                byte[] target = destinationHll != null ? (byte[])destinationHll.Clone() : HyperLogLog.Create();
                if (!HyperLogLog.StoreMerged(ref target, max, useDense)) throw new CommandException(RedisErrors.CorruptHyperLogLog);
                await WriteInPlaceAsync(s, context, request.Destination, destination, target, ValueEncodingHints.HyperLogLog, "pfadd", token).ConfigureAwait(false);
                return new OkResult();
            }, token);
        }

        #endregion

        #region Private-Methods-HyperLogLogs

        /// <summary>
        /// A string's bytes, which must be a valid HyperLogLog (Redis <c>isHLLObjectOrReply</c>).
        /// </summary>
        private static async Task<byte[]> ReadHyperLogLogAsync(PostgresqlEngineSession s, DataTypeContext context, Extent e, CancellationToken token)
        {
            byte[] value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
            if (!HyperLogLog.IsValid(value)) throw new CommandException(RedisErrors.NotHyperLogLog);
            CommandBudget.Hold(value.Length);
            // A copy, so in-place register changes never touch a cached or staged buffer.
            return (byte[])value.Clone();
        }

        #endregion
    }
}
