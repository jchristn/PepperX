namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for strings (<see cref="IStringEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryStringOperations
    {
        #region Private-Members

        private static readonly string _LcsNotString = "ERR The specified keys must contain string values";
        private static readonly string _LcsTooLarge = "ERR Insufficient memory, transient memory for LCS exceeds proto-max-bulk-len";
        private static readonly string _ConditionNotString = "ERR Key should be of string type if conditions are specified";
        private static readonly long _LcsMaxBytes = 512L * 1024 * 1024;

        private readonly MemoryEngineCore _Core;
        private readonly Func<MemoryContainer, StringIncrementRequest, StringIncrementResult> _IncrementHeld;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryStringOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
            _IncrementHeld = IncrementHeld;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IStringEngine.StringGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringValueResult> StringGetAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            StringValueResult result = new StringValueResult();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value != null) result.Value = MemoryEngineCore.StringBytes(value);
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringSetResult> StringSetAsync(DataTypeContext context, StringSetRequest request, CancellationToken token)
        {
            StringSetResult result = new StringSetResult();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = l.Container!;
                MemoryEntry? existing = _Core.Lookup(container, request.Key);
                MemoryStringValue? current = existing != null ? existing.Value as MemoryStringValue : null;
                if (existing != null && current == null && (request.ReturnOldValue || ComparesValue(request.Condition)))
                    throw new CommandException(RedisErrors.WrongType);
                if (current != null && request.ConditionError != null) throw new CommandException(request.ConditionError);
                if (request.ReturnOldValue && current != null) result.OldValue = MemoryEngineCore.StringBytes(current);
                if (!ConditionHolds(request.Condition, existing, current, request.Comparand)) return result;

                DateTime? expires;
                bool expired = ResolveWriteExpiry(context, container, existing, request.Expiration, "set", out expires);
                result.Written = true;
                if (expired)
                {
                    if (existing != null) MemoryStringHelpers.DeleteExpired(_Core, container, existing);
                    return result;
                }

                MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, request.Value ?? Array.Empty<byte>(), expires, false, null, true);
                _Core.PublishWritten(container, entry, "set");
                // SET EX / PX / EXAT / PXAT, SETEX, and PSETEX notify "expire" after "set", as Redis does.
                if (expires.HasValue && request.Expiration != null && request.Expiration.HasTime) _Core.PublishExpiryChanged(container, entry, "expire");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringGetExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringValueResult> StringGetExAsync(DataTypeContext context, StringGetExRequest request, CancellationToken token)
        {
            StringValueResult result = new StringValueResult();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value == null || entry == null) return result;
                if (request.ExpirationError != null) throw new CommandException(request.ExpirationError);

                MemoryContainer container = l.Container!;
                result.Value = MemoryEngineCore.StringBytes(value);
                ExpirationSpec spec = request.Expiration ?? ExpirationSpec.None;
                if (spec.Kind == ExpirationKindEnum.Persist)
                {
                    if (entry.ExpiresUtc.HasValue)
                    {
                        _Core.SetExpiry(entry, null);
                        _Core.PublishExpiryChanged(container, entry, "persist");
                    }
                }
                else if (spec.HasTime)
                {
                    long nowMs = _Core.NowMs(context);
                    long unixMs = MemoryStringHelpers.ExpiryMs(spec, nowMs, "getex");
                    if (unixMs <= nowMs)
                    {
                        MemoryStringHelpers.DeleteExpired(_Core, container, entry);
                    }
                    else
                    {
                        _Core.SetExpiry(entry, MemoryEngineCore.FromUnixMs(unixMs));
                        _Core.PublishExpiryChanged(container, entry, "expire");
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringGetDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringValueResult> StringGetDeleteAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            StringValueResult result = new StringValueResult();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value == null || entry == null) return result;
                result.Value = MemoryEngineCore.StringBytes(value);
                if (_Core.Remove(l.Container!, entry)) _Core.PublishDeleted(l.Container!, entry, "del");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringMultiGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringMultiGetResult> StringMultiGetAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            StringMultiGetResult result = new StringMultiGetResult();
            result.Values = new List<byte[]?>(request.Keys.Count);
            MemoryContainer? container = _Core.FindContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                for (int i = 0; i < request.Keys.Count; i++)
                {
                    MemoryEntry? entry = _Core.ReadLookup(held.Shared, container, request.Keys[i]);
                    _Core.Accessed(context, entry);
                    MemoryStringValue? value = entry != null ? entry.Value as MemoryStringValue : null;
                    result.Values.Add(value != null ? MemoryEngineCore.StringBytes(value) : null);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringMultiSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringMultiSetResult> StringMultiSetAsync(DataTypeContext context, StringMultiSetRequest request, CancellationToken token)
        {
            StringMultiSetResult result = new StringMultiSetResult();
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            List<string> keys = new List<string>(request.Entries.Count);
            for (int i = 0; i < request.Entries.Count; i++) keys.Add(request.Entries[i].Key);

            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                if (request.Condition == StringConditionEnum.IfNotExists || request.Condition == StringConditionEnum.IfExists)
                {
                    bool wantExists = request.Condition == StringConditionEnum.IfExists;
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if ((_Core.Lookup(container, keys[i]) != null) != wantExists) return result;
                    }
                }

                ExpirationSpec spec = request.Expiration ?? ExpirationSpec.None;
                for (int i = 0; i < request.Entries.Count; i++)
                {
                    StringKeyValue pair = request.Entries[i];
                    MemoryEntry? existing = _Core.Lookup(container, pair.Key);
                    DateTime? expires;
                    bool expired = ResolveWriteExpiry(context, container, existing, spec, "msetex", out expires);
                    if (expired)
                    {
                        if (existing != null) MemoryStringHelpers.DeleteExpired(_Core, container, existing);
                        continue;
                    }

                    MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, pair.Key, pair.Value ?? Array.Empty<byte>(), expires, false, null, true);
                    _Core.PublishWritten(container, entry, "set");
                }

                result.Written = true;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StringLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value != null) result.Count = value.Length;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringAppendAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StringAppendAsync(DataTypeContext context, StringAppendRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            byte[] suffix = request.Value ?? Array.Empty<byte>();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = l.Container!;
                MemoryEntry? existing;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, request.Key, out existing);
                MemoryEntry entry;
                if (value == null || existing == null)
                {
                    MemoryStringHelpers.CheckLength(_Core, suffix.Length);
                    entry = MemoryStringHelpers.Store(_Core, container, null, request.Key, suffix, _Core.DefaultExpiry(container));
                    result.Count = suffix.Length;
                }
                else
                {
                    long length = value.Length + suffix.Length;
                    MemoryStringHelpers.CheckLength(_Core, length);
                    byte[] combined = MemoryStringHelpers.CopyGrown(value, length);
                    Buffer.BlockCopy(suffix, 0, combined, (int)value.Length, suffix.Length);
                    entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, combined, existing.ExpiresUtc, true);
                    result.Count = length;
                }

                _Core.PublishWritten(container, entry, "append");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringGetRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringValueResult> StringGetRangeAsync(DataTypeContext context, StringGetRangeRequest request, CancellationToken token)
        {
            StringValueResult result = new StringValueResult();
            result.Value = Array.Empty<byte>();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value == null) return result;

                long length = value.Length;
                long start = request.Start;
                long end = request.End;
                if (start < 0 && end < 0 && start > end) return result;
                if (start < 0) start = length + start;
                if (end < 0) end = length + end;
                if (start < 0) start = 0;
                if (end < 0) end = 0;
                if (end >= length) end = length - 1;
                if (length == 0 || start > end) return result;

                byte[] slice = new byte[end - start + 1];
                if (value.Payload != null) value.Payload.Read(start, slice);
                result.Value = slice;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringSetRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StringSetRangeAsync(DataTypeContext context, StringSetRangeRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            byte[] patch = request.Value ?? Array.Empty<byte>();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = l.Container!;
                MemoryEntry? existing;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, request.Key, out existing);
                if (patch.Length == 0)
                {
                    result.Count = value != null ? value.Length : 0;
                    return result;
                }

                // Saturate rather than overflow, so an offset near the 64-bit limit is refused as too long.
                long length = request.Offset > Int64.MaxValue - patch.Length ? Int64.MaxValue : request.Offset + patch.Length;
                MemoryStringHelpers.CheckLength(_Core, length);
                byte[] bytes = MemoryStringHelpers.CopyGrown(value, length);
                Buffer.BlockCopy(patch, 0, bytes, (int)request.Offset, patch.Length);
                DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, bytes, expires, true);
                _Core.PublishWritten(container, entry, "setrange");
                result.Count = bytes.Length;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringIncrementAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringIncrementResult> StringIncrementAsync(DataTypeContext context, StringIncrementRequest request, CancellationToken token)
        {
            // A hot counter's increments are run back to back by whoever holds its stripe (MemoryEngineCore.RunKeyWriteAsync).
            return await _Core.RunKeyWriteAsync(context, request.Key, request, _IncrementHeld, token).ConfigureAwait(false);
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringIncrementFloatAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringIncrementFloatResult> StringIncrementFloatAsync(DataTypeContext context, StringIncrementFloatRequest request, CancellationToken token)
        {
            StringIncrementFloatResult result = new StringIncrementFloatResult();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = l.Container!;
                MemoryEntry? existing;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, request.Key, out existing);
                double current = 0;
                byte[]? currentText = value != null ? MemoryEngineCore.StringBytes(value) : null;
                if (currentText != null && !MemoryStringHelpers.TryParseFloat(currentText, out current))
                    throw new CommandException(RedisErrors.NotFloat);

                double next = current + request.Delta;
                if (Double.IsNaN(next) || Double.IsInfinity(next)) throw new CommandException(RedisErrors.IncrementNanOrInfinity);

                byte[] text = RedisFloatText.Add(currentText, current, request.DeltaText, request.Delta);
                DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, text, expires);
                _Core.PublishWritten(container, entry, "incrbyfloat");
                result.Value = next;
                result.Text = text;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringIncrementExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringIncrementExResult> StringIncrementExAsync(DataTypeContext context, StringIncrementExRequest request, CancellationToken token)
        {
            StringIncrementExResult result = new StringIncrementExResult();
            result.IsFloat = request.IsFloat;
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = l.Container!;
                MemoryEntry? existing;
                MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, request.Key, out existing);
                byte[] text;
                if (request.IsFloat)
                {
                    double current = 0;
                    if (value != null && !MemoryStringHelpers.TryParseFloat(MemoryEngineCore.StringBytes(value), out current))
                        throw new CommandException(RedisErrors.NotFloat);

                    double lower = request.FloatLowerBound ?? -Double.MaxValue;
                    double upper = request.FloatUpperBound ?? Double.MaxValue;
                    double next = current + request.FloatDelta;
                    if (Double.IsNaN(next) || Double.IsInfinity(next)) throw new CommandException(RedisErrors.IncrementNanOrInfinity);
                    if (next < lower || next > upper)
                    {
                        if (!request.Saturate)
                        {
                            result.FloatValueText = MemoryStringHelpers.FormatHuman(current);
                            result.FloatAppliedText = MemoryStringHelpers.FormatHuman(0);
                            return result;
                        }

                        next = next > upper ? upper : lower;
                    }

                    text = MemoryStringHelpers.FormatHuman(next);
                    result.FloatValueText = text;
                    result.FloatAppliedText = MemoryStringHelpers.FormatHuman(next - current);
                }
                else
                {
                    long current = 0;
                    if (value != null && !TryParseInteger(value, out current)) throw new CommandException(RedisErrors.NotInteger);

                    long lower = request.IntegerLowerBound ?? Int64.MinValue;
                    long upper = request.IntegerUpperBound ?? Int64.MaxValue;
                    long delta = request.IntegerDelta;
                    bool overflow = (delta > 0 && current > Int64.MaxValue - delta) || (delta < 0 && current < Int64.MinValue - delta);
                    long next = unchecked(current + delta);
                    if (overflow || next < lower || next > upper)
                    {
                        if (!request.Saturate)
                        {
                            result.IntegerValue = current;
                            result.IntegerApplied = 0;
                            return result;
                        }

                        if (overflow) next = delta > 0 ? upper : lower;
                        else next = next > upper ? upper : lower;
                    }

                    text = MemoryStringHelpers.FormatLong(next);
                    result.IntegerValue = next;
                    result.IntegerApplied = unchecked(next - current);
                }

                DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                bool expired = false;
                ExpirationSpec spec = request.Expiration ?? ExpirationSpec.None;
                if (spec.Kind == ExpirationKindEnum.Persist)
                {
                    expires = null;
                }
                else if (spec.HasTime && !(request.OnlyIfNoExpiry && existing != null && existing.ExpiresUtc.HasValue))
                {
                    long nowMs = _Core.NowMs(context);
                    long unixMs = MemoryStringHelpers.ExpiryMs(spec, nowMs, "increx");
                    if (unixMs <= nowMs) expired = true;
                    else expires = MemoryEngineCore.FromUnixMs(unixMs);
                }

                if (expired)
                {
                    if (existing != null) MemoryStringHelpers.DeleteExpired(_Core, container, existing);
                    return result;
                }

                MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, text, expires);
                _Core.PublishWritten(container, entry, "increx");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringLcsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringLcsResult> StringLcsAsync(DataTypeContext context, StringLcsRequest request, CancellationToken token)
        {
            byte[] a;
            byte[] b;
            MemoryContainer? container = _Core.FindContainer(context.Container);
            List<string> keys = new List<string>(2);
            keys.Add(request.FirstKey);
            keys.Add(request.SecondKey);
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, keys, token).ConfigureAwait(false))
            {
                a = LcsInput(context, held.Shared, container, request.FirstKey);
                b = LcsInput(context, held.Shared, container, request.SecondKey);
            }

            return Lcs(a, b, request, token);
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringDeleteIfAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StringDeleteIfAsync(DataTypeContext context, StringDeleteIfRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock l = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(l.Container, request.Key);
                if (entry == null) return result;
                MemoryContainer container = l.Container!;
                if (request.Condition != StringConditionEnum.Always)
                {
                    MemoryStringValue? value = entry.Value as MemoryStringValue;
                    if (value == null) throw new CommandException(_ConditionNotString);
                    if (request.ConditionError != null) throw new CommandException(request.ConditionError);
                    if (!ConditionHolds(request.Condition, entry, value, request.Comparand)) return result;
                }

                if (_Core.Remove(container, entry))
                {
                    _Core.PublishDeleted(container, entry, "del");
                    result.Count = 1;
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringDigestAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StringDigestResult> StringDigestAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            StringDigestResult result = new StringDigestResult();
            using (MemoryKeyLock l = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStringValue? value = _Core.ReadLookup<MemoryStringValue>(l.Shared, l.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (value != null) result.Digest = MemoryStringHelpers.Digest(value);
            }

            return result;
        }

        #endregion

        #region Private-Methods

        private StringIncrementResult IncrementHeld(MemoryContainer container, StringIncrementRequest request)
        {
            // The key's stripe is held exclusively, possibly by another command's thread.
            MemoryEntry? existing;
            MemoryStringValue? value = _Core.Lookup<MemoryStringValue>(container, request.Key, out existing);
            long current = 0;
            if (value != null && !TryParseInteger(value, out current)) throw new CommandException(RedisErrors.NotInteger);

            long delta = request.Delta;
            if ((delta < 0 && current < 0 && delta < Int64.MinValue - current) || (delta > 0 && current > 0 && delta > Int64.MaxValue - current))
                throw new CommandException(RedisErrors.IncrementOverflow);

            long next = current + delta;
            DateTime? expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
            MemoryEntry entry = MemoryStringHelpers.Store(_Core, container, existing, request.Key, MemoryStringHelpers.FormatLong(next), expires);
            _Core.PublishWritten(container, entry, "incrby");
            StringIncrementResult result = new StringIncrementResult();
            result.Value = next;
            return result;
        }

        private static bool ComparesValue(StringConditionEnum condition)
        {
            return condition == StringConditionEnum.IfEqual || condition == StringConditionEnum.IfNotEqual
                || condition == StringConditionEnum.IfDigestEqual || condition == StringConditionEnum.IfDigestNotEqual;
        }

        private static bool ConditionHolds(StringConditionEnum condition, MemoryEntry? existing, MemoryStringValue? current, byte[]? comparand)
        {
            switch (condition)
            {
                case StringConditionEnum.IfNotExists:
                    return existing == null;
                case StringConditionEnum.IfExists:
                    return existing != null;
                case StringConditionEnum.IfEqual:
                    return current != null && MemoryStringHelpers.ValueEquals(current, comparand);
                case StringConditionEnum.IfNotEqual:
                    return current == null || !MemoryStringHelpers.ValueEquals(current, comparand);
                case StringConditionEnum.IfDigestEqual:
                    return current != null && MemoryStringHelpers.DigestEquals(MemoryStringHelpers.Digest(current), comparand);
                case StringConditionEnum.IfDigestNotEqual:
                    return current == null || !MemoryStringHelpers.DigestEquals(MemoryStringHelpers.Digest(current), comparand);
                default:
                    return true;
            }
        }

        /// <summary>
        /// The expiry a string write leaves on a key: kept (<c>KEEPTTL</c>), the container default (no expiry
        /// given), or the given time. Returns true when the given time is already past (the key is deleted).
        /// </summary>
        private bool ResolveWriteExpiry(DataTypeContext context, MemoryContainer container, MemoryEntry? existing, ExpirationSpec? spec, string command, out DateTime? expires)
        {
            expires = null;
            if (spec == null || spec.Kind == ExpirationKindEnum.None)
            {
                expires = _Core.DefaultExpiry(container);
                return false;
            }

            if (spec.Kind == ExpirationKindEnum.KeepTtl)
            {
                expires = existing != null ? existing.ExpiresUtc : _Core.DefaultExpiry(container);
                return false;
            }

            if (spec.Kind == ExpirationKindEnum.Persist) return false;

            long nowMs = _Core.NowMs(context);
            long unixMs = MemoryStringHelpers.ExpiryMs(spec, nowMs, command);
            if (unixMs <= nowMs) return true;
            expires = MemoryEngineCore.FromUnixMs(unixMs);
            return false;
        }

        private static bool TryParseInteger(MemoryStringValue value, out long result)
        {
            result = 0;
            if (value.Length == 0 || value.Length > 20) return false;
            return CommandArguments.TryParseLong(MemoryEngineCore.StringBytes(value), out result);
        }

        private byte[] LcsInput(DataTypeContext context, bool shared, MemoryContainer? container, string key)
        {
            MemoryEntry? entry = _Core.ReadLookup(shared, container, key);
            _Core.Accessed(context, entry);
            if (entry == null) return Array.Empty<byte>();
            MemoryStringValue? value = entry.Value as MemoryStringValue;
            if (value == null) throw new CommandException(_LcsNotString);
            return MemoryEngineCore.StringBytes(value);
        }

        /// <summary>
        /// Redis's <c>lcsCommand</c>: a dynamic-programming table, then a walk back from the end that builds the
        /// subsequence and the match ranges (latest first).
        /// </summary>
        private StringLcsResult Lcs(byte[] a, byte[] b, StringLcsRequest request, CancellationToken token)
        {
            StringLcsResult result = new StringLcsResult();
            int alen = a.Length;
            int blen = b.Length;
            long cells = (long)(alen + 1) * (blen + 1);
            long limit = _Core.Store.MaxObjectBytes > 0 && _Core.Store.MaxObjectBytes < _LcsMaxBytes ? _Core.Store.MaxObjectBytes : _LcsMaxBytes;
            if (cells * sizeof(uint) > limit || cells > Array.MaxLength) throw new CommandException(_LcsTooLarge);

            int stride = blen + 1;
            CommandBudget.Hold(cells * sizeof(uint));
            uint[] dp = new uint[cells];
            for (int i = 1; i <= alen; i++)
            {
                token.ThrowIfCancellationRequested();
                int row = i * stride;
                int prev = row - stride;
                byte ai = a[i - 1];
                for (int j = 1; j <= blen; j++)
                {
                    if (ai == b[j - 1])
                    {
                        dp[row + j] = dp[prev + j - 1] + 1;
                    }
                    else
                    {
                        uint up = dp[prev + j];
                        uint left = dp[row + j - 1];
                        dp[row + j] = up > left ? up : left;
                    }
                }
            }

            uint idx = dp[alen * stride + blen];
            result.Length = idx;
            if (request.Mode == LcsModeEnum.Length) return result;

            bool indexes = request.Mode == LcsModeEnum.Indexes;
            byte[]? sequence = indexes ? null : new byte[idx];
            long minMatch = request.MinMatchLength;
            int x = alen;
            int y = blen;
            int aStart = alen;
            int aEnd = 0;
            int bStart = 0;
            int bEnd = 0;
            while (x > 0 && y > 0)
            {
                bool emit = false;
                if (a[x - 1] == b[y - 1])
                {
                    if (sequence != null) sequence[idx - 1] = a[x - 1];
                    if (aStart == alen)
                    {
                        aStart = x - 1;
                        aEnd = x - 1;
                        bStart = y - 1;
                        bEnd = y - 1;
                    }
                    else if (aStart == x && bStart == y)
                    {
                        aStart--;
                        bStart--;
                    }
                    else
                    {
                        emit = true;
                    }

                    if (aStart == 0 || bStart == 0) emit = true;
                    idx--;
                    x--;
                    y--;
                }
                else
                {
                    uint lcs1 = dp[(x - 1) * stride + y];
                    uint lcs2 = dp[x * stride + y - 1];
                    if (lcs1 > lcs2) x--;
                    else y--;
                    if (aStart != alen) emit = true;
                }

                if (emit)
                {
                    long matchLength = aEnd - aStart + 1;
                    if (indexes && (minMatch == 0 || matchLength >= minMatch))
                    {
                        StringLcsMatch match = new StringLcsMatch();
                        match.FirstStart = aStart;
                        match.FirstEnd = aEnd;
                        match.SecondStart = bStart;
                        match.SecondEnd = bEnd;
                        match.Length = matchLength;
                        CommandBudget.Grow(result.Matches.Count, 72, token);
                        result.Matches.Add(match);
                    }

                    aStart = alen;
                }
            }

            if (sequence != null) result.Sequence = sequence;
            return result;
        }

        #endregion
    }
}
