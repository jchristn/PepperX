namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO.Hashing;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// String operations of the Durable engine. Every write goes through
    /// <see cref="PostgresqlEngineSession.WriteStringAsync"/> inside the key lock, so read-modify-write commands
    /// (INCR, APPEND, SETRANGE, ...) are atomic across nodes (M8-03) and strings keep extent files, checksums, the
    /// cache, and read leases.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-Strings

        private const string KeyNotString = "ERR Key should be of string type if conditions are specified";
        private const string LcsNotStrings = "ERR The specified keys must contain string values";
        private const string LcsTooLarge = "ERR Insufficient memory, transient memory for LCS exceeds proto-max-bulk-len";
        private const long LcsMaxCells = 1L << 28;

        #endregion

        #region Public-Methods-Strings

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                if (e == null) return new StringValueResult();
                return new StringValueResult { Value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringSetResult> StringSetAsync(DataTypeContext context, StringSetRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                bool compares = request.Condition == StringConditionEnum.IfEqual || request.Condition == StringConditionEnum.IfNotEqual
                    || request.Condition == StringConditionEnum.IfDigestEqual || request.Condition == StringConditionEnum.IfDigestNotEqual;
                Extent? e = (request.ReturnOldValue || compares)
                    ? await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false)
                    : await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e != null && e.ValueType == ValueTypeEnum.String && request.ConditionError != null) throw new CommandException(request.ConditionError);

                StringSetResult result = new StringSetResult();
                byte[]? old = null;
                if (e != null && (request.ReturnOldValue || compares)) old = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                result.OldValue = request.ReturnOldValue ? old : null;

                if (!ConditionHolds(request.Condition, e, old, request.Comparand)) return result;

                DateTime? expires = await SetExpiryForAsync(s, context, request.Expiration, e, "set", token).ConfigureAwait(false);
                if (expires.HasValue && expires.Value <= s.Now)
                {
                    // An absolute time already past: the write happens and the key expires at once.
                    if (e != null) await s.DeleteAsync(context.Container, e, true, token).ConfigureAwait(false);
                    result.Written = true;
                    return result;
                }
                Extent stored = await s.WriteStringAsync(context.Container, request.Key, request.Value, expires, null, null, "set", token).ConfigureAwait(false);
                // SET EX / PX / EXAT / PXAT, SETEX, and PSETEX notify "expire" after "set", as Redis does.
                if (expires.HasValue && request.Expiration != null && request.Expiration.HasTime) s.FollowWrite(stored, "expire");
                result.Written = true;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetExAsync(DataTypeContext context, StringGetExRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                if (e == null) return new StringValueResult();
                if (request.ExpirationError != null) throw new CommandException(request.ExpirationError);
                byte[] value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);

                if (request.Expiration.Kind == ExpirationKindEnum.Persist)
                {
                    if (e.ExpiresUtc.HasValue) await s.SetExpiryAsync(context.Container, e, null, token).ConfigureAwait(false);
                }
                else if (request.Expiration.HasTime)
                {
                    long ms;
                    if (!request.Expiration.TryGetUnixMs(s.NowMs, out ms)) throw new CommandException(RedisErrors.InvalidExpireTime("getex"));
                    await s.SetExpiryAsync(context.Container, e, PostgresqlEngineHelpers.FromUnixMs(ms), token).ConfigureAwait(false);
                }
                return new StringValueResult { Value = value };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetDeleteAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                if (e == null) return new StringValueResult();
                byte[] value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                await s.DeleteAsync(context.Container, e, true, token).ConfigureAwait(false);
                return new StringValueResult { Value = value };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringMultiGetResult> StringMultiGetAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.Keys, async s =>
            {
                Dictionary<string, Extent> rows = await s.GetManyAsync(context.Container, request.Keys, token).ConfigureAwait(false);
                StringMultiGetResult result = new StringMultiGetResult();
                // A key can be there many times. Its value is read once.
                Dictionary<string, byte[]>? values = rows.Count < request.Keys.Count ? new Dictionary<string, byte[]>(StringComparer.Ordinal) : null;
                foreach (string key in request.Keys)
                {
                    Extent? e;
                    byte[]? value = null;
                    if ((values == null || !values.TryGetValue(key, out value)) && rows.TryGetValue(key, out e) && e.ValueType == ValueTypeEnum.String)
                    {
                        value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                        values?.Add(key, value);
                    }
                    result.Values.Add(value);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringMultiSetResult> StringMultiSetAsync(DataTypeContext context, StringMultiSetRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                List<string> keys = new List<string>();
                foreach (StringKeyValue kv in request.Entries) keys.Add(kv.Key);
                Dictionary<string, Extent> rows = await s.GetManyAsync(context.Container, keys, token).ConfigureAwait(false);
                if (request.Condition == StringConditionEnum.IfNotExists && rows.Count > 0) return new StringMultiSetResult();
                if (request.Condition == StringConditionEnum.IfExists)
                {
                    foreach (string key in keys)
                    {
                        if (!rows.ContainsKey(key)) return new StringMultiSetResult();
                    }
                }

                foreach (StringKeyValue kv in request.Entries)
                {
                    Extent? e;
                    rows.TryGetValue(kv.Key, out e);
                    DateTime? expires = await SetExpiryForAsync(s, context, request.Expiration, e, "msetex", token).ConfigureAwait(false);
                    if (expires.HasValue && expires.Value <= s.Now)
                    {
                        await s.DeleteKeyAsync(context.Container, kv.Key, true, token).ConfigureAwait(false);
                        rows.Remove(kv.Key);
                        continue;
                    }
                    Extent written = await s.WriteStringAsync(context.Container, kv.Key, kv.Value, expires, null, null, "set", token).ConfigureAwait(false);
                    rows[kv.Key] = written;
                }
                return new StringMultiSetResult { Written = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StringLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                return new CountResult { Count = e == null ? 0 : e.SizeBytes };
            }, token);
        }

        /// <inheritdoc/>
        public async Task<CountResult> StringAppendAsync(DataTypeContext context, StringAppendRequest request, CancellationToken token = default)
        {
            long? ranged = await RangeCommitAsync(context, request.Key, -1, request.Value, "append", token).ConfigureAwait(false);
            if (ranged.HasValue) return new CountResult { Count = ranged.Value };
            return await RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                byte[] current = e == null ? Array.Empty<byte>() : await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                if ((long)current.Length + request.Value.Length > MaxStringBytes) throw new CommandException(RedisErrors.StringTooLong);
                s.RequireMemory((long)current.Length + request.Value.Length);
                byte[] next = new byte[current.Length + request.Value.Length];
                Buffer.BlockCopy(current, 0, next, 0, current.Length);
                Buffer.BlockCopy(request.Value, 0, next, current.Length, request.Value.Length);
                await WriteInPlaceAsync(s, context, request.Key, e, next, e == null ? null : ValueEncodingHints.RawString, "append", token).ConfigureAwait(false);
                return new CountResult { Count = next.LongLength };
            }, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetRangeAsync(DataTypeContext context, StringGetRangeRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                if (e == null) return new StringValueResult { Value = Array.Empty<byte>() };
                byte[] value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                long length = value.LongLength;
                long start = request.Start;
                long end = request.End;
                if (start < 0 && end < 0 && start > end) return new StringValueResult { Value = Array.Empty<byte>() };
                if (start < 0) start = length + start;
                if (end < 0) end = length + end;
                if (start < 0) start = 0;
                if (end < 0) end = 0;
                if (end >= length) end = length - 1;
                if (length == 0 || start > end) return new StringValueResult { Value = Array.Empty<byte>() };
                byte[] slice = new byte[end - start + 1];
                Buffer.BlockCopy(value, (int)start, slice, 0, slice.Length);
                return new StringValueResult { Value = slice };
            }, token);
        }

        /// <inheritdoc/>
        public async Task<CountResult> StringSetRangeAsync(DataTypeContext context, StringSetRangeRequest request, CancellationToken token = default)
        {
            if (request.Offset >= 0)
            {
                long? ranged = await RangeCommitAsync(context, request.Key, request.Offset, request.Value, "setrange", token).ConfigureAwait(false);
                if (ranged.HasValue) return new CountResult { Count = ranged.Value };
            }
            return await RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                if (e == null && request.Value.Length == 0) return new CountResult();
                if (request.Value.Length > 0 && request.Offset > MaxStringBytes - request.Value.Length) throw new CommandException(RedisErrors.StringTooLong);
                byte[] current = e == null ? Array.Empty<byte>() : await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                if (request.Value.Length == 0) return new CountResult { Count = current.LongLength };

                long length = Math.Max(current.LongLength, request.Offset + request.Value.Length);
                s.RequireMemory(length);
                byte[] next = new byte[length];
                Buffer.BlockCopy(current, 0, next, 0, current.Length);
                Buffer.BlockCopy(request.Value, 0, next, (int)request.Offset, request.Value.Length);
                await WriteInPlaceAsync(s, context, request.Key, e, next, e == null ? null : ValueEncodingHints.RawString, "setrange", token).ConfigureAwait(false);
                return new CountResult { Count = length };
            }, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task<StringIncrementResult> StringIncrementAsync(DataTypeContext context, StringIncrementRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                long current = 0;
                if (e != null)
                {
                    byte[] value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                    if (!TryParseRedisInteger(value, out current)) throw new CommandException(RedisErrors.NotInteger);
                }
                long next;
                try
                {
                    next = checked(current + request.Delta);
                }
                catch (OverflowException)
                {
                    throw new CommandException(RedisErrors.IncrementOverflow);
                }
                await WriteInPlaceAsync(s, context, request.Key, e, Encoding.ASCII.GetBytes(next.ToString(CultureInfo.InvariantCulture)), null, "incrby", token).ConfigureAwait(false);
                return new StringIncrementResult { Value = next };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringIncrementFloatResult> StringIncrementFloatAsync(DataTypeContext context, StringIncrementFloatRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                byte[]? currentText = null;
                double current = 0;
                if (e != null)
                {
                    currentText = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                    if (!TryParseRedisFloat(currentText, out current)) throw new CommandException(RedisErrors.NotFloat);
                }
                double next = current + request.Delta;
                if (Double.IsNaN(next) || Double.IsInfinity(next)) throw new CommandException(RedisErrors.IncrementNanOrInfinity);
                byte[] text = RedisFloatText.Add(currentText, current, request.DeltaText, request.Delta);
                await WriteInPlaceAsync(s, context, request.Key, e, text, null, "incrbyfloat", token).ConfigureAwait(false);
                return new StringIncrementFloatResult { Value = next, Text = text };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringIncrementExResult> StringIncrementExAsync(DataTypeContext context, StringIncrementExRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                byte[]? currentText = e == null ? null : await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                StringIncrementExResult result = new StringIncrementExResult { IsFloat = request.IsFloat };
                byte[] stored;

                if (!request.IsFloat)
                {
                    long current = 0;
                    if (currentText != null && !TryParseRedisInteger(currentText, out current)) throw new CommandException(RedisErrors.NotInteger);
                    long lower = request.IntegerLowerBound ?? Int64.MinValue;
                    long upper = request.IntegerUpperBound ?? Int64.MaxValue;
                    System.Numerics.BigInteger wide = (System.Numerics.BigInteger)current + request.IntegerDelta;
                    long next;
                    if (wide < lower || wide > upper)
                    {
                        if (!request.Saturate)
                        {
                            result.IntegerValue = current;
                            result.IntegerApplied = 0;
                            return result;
                        }
                        next = wide < lower ? lower : upper;
                    }
                    else
                    {
                        next = (long)wide;
                    }
                    result.IntegerValue = next;
                    result.IntegerApplied = (long)((System.Numerics.BigInteger)next - current);
                    stored = Encoding.ASCII.GetBytes(next.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    double current = 0;
                    if (currentText != null && !TryParseRedisFloat(currentText, out current)) throw new CommandException(RedisErrors.NotFloat);
                    double next = current + request.FloatDelta;
                    if (Double.IsNaN(next) || Double.IsInfinity(next)) throw new CommandException(RedisErrors.IncrementNanOrInfinity);
                    double lower = request.FloatLowerBound ?? Double.NegativeInfinity;
                    double upper = request.FloatUpperBound ?? Double.PositiveInfinity;
                    if (next < lower || next > upper)
                    {
                        if (!request.Saturate)
                        {
                            result.FloatValueText = currentText == null ? Encoding.ASCII.GetBytes("0") : RedisFloatText.Format(null, current);
                            result.FloatAppliedText = Encoding.ASCII.GetBytes("0");
                            return result;
                        }
                        double bound = next < lower ? lower : upper;
                        stored = RedisFloatText.Format(null, bound);
                        result.FloatAppliedText = RedisFloatText.Subtract(stored, bound, currentText, current);
                    }
                    else
                    {
                        stored = RedisFloatText.Add(currentText, current, null, request.FloatDelta);
                        result.FloatAppliedText = RedisFloatText.Format(null, request.FloatDelta);
                    }
                    result.FloatValueText = stored;
                }

                // Expiry: kept by default, removed by PERSIST, set by a time (ENX: only when the key has none).
                DateTime? expires = e?.ExpiresUtc;
                if (e == null) expires = s.DefaultExpiry(await s.RequireContainerAsync(context.Container, token).ConfigureAwait(false));
                if (request.Expiration.Kind == ExpirationKindEnum.Persist)
                {
                    expires = null;
                }
                else if (request.Expiration.HasTime && !(request.OnlyIfNoExpiry && e != null && e.ExpiresUtc.HasValue))
                {
                    long ms;
                    if (!request.Expiration.TryGetUnixMs(s.NowMs, out ms)) throw new CommandException(RedisErrors.InvalidExpireTime("increx"));
                    expires = PostgresqlEngineHelpers.FromUnixMs(ms);
                }
                if (expires.HasValue && expires.Value <= s.Now)
                {
                    if (e != null) await s.DeleteAsync(context.Container, e, true, token).ConfigureAwait(false);
                    return result;
                }
                await s.WriteStringAsync(context.Container, request.Key, stored, expires, e, null, "increx", token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringLcsResult> StringLcsAsync(DataTypeContext context, StringLcsRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? first = await s.GetAsync(context.Container, request.FirstKey, token).ConfigureAwait(false);
                Extent? second = await s.GetAsync(context.Container, request.SecondKey, token).ConfigureAwait(false);
                if ((first != null && first.ValueType != ValueTypeEnum.String) || (second != null && second.ValueType != ValueTypeEnum.String))
                {
                    throw new CommandException(LcsNotStrings);
                }
                byte[] a = first == null ? Array.Empty<byte>() : await s.ReadStringAsync(context.Container, first, token).ConfigureAwait(false);
                byte[] b = second == null ? Array.Empty<byte>() : await s.ReadStringAsync(context.Container, second, token).ConfigureAwait(false);
                return ComputeLcs(a, b, request, token);
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StringDeleteIfAsync(DataTypeContext context, StringDeleteIfRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (request.Condition == StringConditionEnum.Always && request.ConditionError == null)
                {
                    if (e == null) return new CountResult();
                    await s.DeleteAsync(context.Container, e, true, token).ConfigureAwait(false);
                    return new CountResult { Count = 1 };
                }
                if (e == null) return new CountResult();
                if (e.ValueType != ValueTypeEnum.String) throw new CommandException(KeyNotString);
                if (request.ConditionError != null) throw new CommandException(request.ConditionError);
                byte[] value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                if (!ConditionHolds(request.Condition, e, value, request.Comparand)) return new CountResult();
                await s.DeleteAsync(context.Container, e, true, token).ConfigureAwait(false);
                return new CountResult { Count = 1 };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StringDigestResult> StringDigestAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.String, token).ConfigureAwait(false);
                if (e == null) return new StringDigestResult();
                byte[] value = await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false);
                return new StringDigestResult { Digest = Digest(value) };
            }, token);
        }

        #endregion

        #region Private-Methods-Strings

        /// <summary>
        /// FP2.6: <c>APPEND</c> and <c>SETRANGE</c> on a large string outside <c>MULTI</c> and scripts write only the new bytes,
        /// as a range commit of the object write service, which takes the same key lock as this engine. Null when the command
        /// takes the engine's path (see <c>ObjectWriteService.RespRangeAsync</c>); always null inside a transaction or a
        /// script, or with a fixed command time.
        /// </summary>
        private Task<long?> RangeCommitAsync(DataTypeContext context, string key, long offset, byte[]? value, string command, CancellationToken token)
        {
            if (value == null || value.Length == 0 || AmbientSession != null || context.NowUtc.HasValue) return Task.FromResult<long?>(null);
            return Writes.RespRangeAsync(context.Container.Id, key, offset, value, MaxStringBytes, command, token);
        }

        /// <summary>
        /// Rewrite a string in place (APPEND, SETRANGE, INCR, SETBIT, ...): the expiry, content type, labels, tags,
        /// and metadata object carry over; a new key gets the container's default time to live. The encoding hint
        /// replaces the old one (<see cref="ValueEncodingHints.RawString"/> for APPEND-style changes, null for
        /// INCR-style ones, which Redis re-encodes).
        /// </summary>
        private async Task<Extent> WriteInPlaceAsync(PostgresqlEngineSession s, DataTypeContext context, string key, Extent? existing, byte[] value, string? encodingHint, string command, CancellationToken token)
        {
            DateTime? expires;
            if (existing != null) expires = existing.ExpiresUtc;
            else expires = s.DefaultExpiry(await s.RequireContainerAsync(context.Container, token).ConfigureAwait(false));
            return await s.WriteStringAsync(context.Container, key, value, expires, existing, encodingHint, command, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The expiry a SET-style write stores: a time, the key's current expiry (<c>KEEPTTL</c>), or, with no
        /// option, none (the container's default time to live when it has one).
        /// </summary>
        private static async Task<DateTime?> SetExpiryForAsync(PostgresqlEngineSession s, DataTypeContext context, ExpirationSpec spec, Extent? existing, string command, CancellationToken token)
        {
            if (spec.Kind == ExpirationKindEnum.KeepTtl) return existing?.ExpiresUtc;
            if (spec.HasTime)
            {
                long ms;
                if (!spec.TryGetUnixMs(s.NowMs, out ms)) throw new CommandException(RedisErrors.InvalidExpireTime(command));
                return PostgresqlEngineHelpers.FromUnixMs(ms);
            }
            return s.DefaultExpiry(await s.RequireContainerAsync(context.Container, token).ConfigureAwait(false));
        }

        private static bool ConditionHolds(StringConditionEnum condition, Extent? existing, byte[]? value, byte[]? comparand)
        {
            switch (condition)
            {
                case StringConditionEnum.IfNotExists:
                    return existing == null;
                case StringConditionEnum.IfExists:
                    return existing != null;
                case StringConditionEnum.IfEqual:
                    return value != null && comparand != null && value.AsSpan().SequenceEqual(comparand);
                case StringConditionEnum.IfNotEqual:
                    return value == null || comparand == null || !value.AsSpan().SequenceEqual(comparand);
                case StringConditionEnum.IfDigestEqual:
                    return value != null && comparand != null && String.Equals(Digest(value), Encoding.ASCII.GetString(comparand), StringComparison.OrdinalIgnoreCase);
                case StringConditionEnum.IfDigestNotEqual:
                    return value == null || comparand == null || !String.Equals(Digest(value), Encoding.ASCII.GetString(comparand), StringComparison.OrdinalIgnoreCase);
                default:
                    return true;
            }
        }

        private static string Digest(byte[] value)
        {
            return XxHash3.HashToUInt64(value).ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Redis <c>string2ll</c>: a canonical 64-bit decimal integer.
        /// </summary>
        private static bool TryParseRedisInteger(byte[] value, out long result)
        {
            result = 0;
            if (!IsRedisInteger(value)) return false;
            return Int64.TryParse(Encoding.ASCII.GetString(value), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);
        }

        /// <summary>
        /// Redis <c>string2ld</c> over a stored value: no leading whitespace, the whole value consumed, not NaN.
        /// </summary>
        private static bool TryParseRedisFloat(byte[] value, out double result)
        {
            result = 0;
            if (value.Length == 0) return false;
            byte first = value[0];
            if (first == (byte)' ' || (first >= (byte)'\t' && first <= (byte)'\r')) return false;
            return RedisDouble.TryParseLoose(value, out result);
        }

        /// <summary>
        /// Redis's LCS: the dynamic-programming table, then a walk back from the ends that emits the subsequence and
        /// the matching ranges, last match first.
        /// </summary>
        private static StringLcsResult ComputeLcs(byte[] a, byte[] b, StringLcsRequest request, CancellationToken token)
        {
            int alen = a.Length;
            int blen = b.Length;
            if ((long)(alen + 1) * (blen + 1) > LcsMaxCells) throw new CommandException(LcsTooLarge);
            int width = blen + 1;
            CommandBudget.Hold((long)(alen + 1) * width * sizeof(uint));
            uint[] table = new uint[(alen + 1) * width];
            for (int i = 1; i <= alen; i++)
            {
                token.ThrowIfCancellationRequested();
                for (int j = 1; j <= blen; j++)
                {
                    if (a[i - 1] == b[j - 1]) table[i * width + j] = table[(i - 1) * width + j - 1] + 1;
                    else table[i * width + j] = Math.Max(table[(i - 1) * width + j], table[i * width + j - 1]);
                }
            }

            int length = (int)table[alen * width + blen];
            StringLcsResult result = new StringLcsResult { Length = length };
            byte[] sequence = new byte[length];
            int idx = length;
            int iPos = alen;
            int jPos = blen;
            long arangeStart = alen;
            long arangeEnd = 0;
            long brangeStart = 0;
            long brangeEnd = 0;
            bool wantMatches = request.Mode == LcsModeEnum.Indexes;
            while (iPos > 0 && jPos > 0)
            {
                bool emit = false;
                if (a[iPos - 1] == b[jPos - 1])
                {
                    sequence[idx - 1] = a[iPos - 1];
                    if (arangeStart == alen)
                    {
                        arangeStart = iPos - 1;
                        arangeEnd = iPos - 1;
                        brangeStart = jPos - 1;
                        brangeEnd = jPos - 1;
                    }
                    else if (arangeStart == iPos && brangeStart == jPos)
                    {
                        arangeStart--;
                        brangeStart--;
                    }
                    else
                    {
                        emit = true;
                    }
                    if (arangeStart == 0 || brangeStart == 0) emit = true;
                    idx--;
                    iPos--;
                    jPos--;
                }
                else
                {
                    uint up = table[(iPos - 1) * width + jPos];
                    uint left = table[iPos * width + jPos - 1];
                    if (up > left) iPos--;
                    else jPos--;
                    if (arangeStart != alen) emit = true;
                }

                if (emit)
                {
                    long matchLength = arangeEnd - arangeStart + 1;
                    if (wantMatches && (request.MinMatchLength == 0 || matchLength >= request.MinMatchLength))
                    {
                        CommandBudget.Grow(result.Matches.Count, 72, token);
                        result.Matches.Add(new StringLcsMatch
                        {
                            FirstStart = arangeStart,
                            FirstEnd = arangeEnd,
                            SecondStart = brangeStart,
                            SecondEnd = brangeEnd,
                            Length = matchLength
                        });
                    }
                    arangeStart = alen;
                }
            }
            result.Sequence = sequence;
            return result;
        }

        #endregion
    }
}
