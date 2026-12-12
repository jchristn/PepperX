namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Set-member expiry operations of the Durable engine (D36: <c>SADDEX</c>, <c>SEXPIRE</c> and its variants,
    /// <c>SPERSIST</c>, <c>STTL</c> and its variants). Expiries live in <c>set_members.expires_utc</c>; every set the
    /// session reads has its expired members removed first (<see cref="PostgresqlEngineSession.ExpireSetMembersAsync"/>),
    /// and the expiry sweeper removes the rest. Every decision uses the command clock; a time at or before it
    /// deletes the member at once, as Redis does.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Set-Member-Expiry

        /// <inheritdoc/>
        public Task<BooleanResult> SetAddExAsync(DataTypeContext context, SetAddExRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                BooleanResult result = new BooleanResult();
                bool setsExpire = request.Expiration.HasTime;
                bool keepTtl = request.Expiration.Kind == ExpirationKindEnum.KeepTtl;
                long target = setsExpire ? SetMemberExpiryMs(request.Expiration, s.NowMs, "saddex") : 0;
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                Dictionary<byte[], DateTime?> rows = extent == null
                    ? new Dictionary<byte[], DateTime?>(ByteOrder.Instance)
                    : await Pg.Sets.ReadExpiriesAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);

                if (request.Condition == SetMemberAddConditionEnum.IfAllExist)
                {
                    if (extent == null) return result;
                    foreach (byte[] member in request.Members)
                    {
                        if (!rows.ContainsKey(member)) return result;
                    }
                }
                else if (request.Condition == SetMemberAddConditionEnum.IfNoneExist && rows.Count > 0)
                {
                    return result;
                }

                if (setsExpire && target <= s.NowMs)
                {
                    if (extent == null || rows.Count == 0) return result;
                    await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                    MemberCountResult removed = await Pg.Sets.RemoveManyAsync(s.Connection, s.Transaction, extent.Id, new List<byte[]>(rows.Keys), token).ConfigureAwait(false);
                    if (removed.Count == 0) return result;
                    s.Changed(context.Container, extent, -removed.Count, -removed.Bytes, "srem");
                    result.Value = true;
                    return result;
                }

                DateTime? expires = setsExpire ? SetFromUnixMs(target) : (DateTime?)null;
                if (extent == null) extent = await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.Set, null, true, token).ConfigureAwait(false);

                List<byte[]> absent = new List<byte[]>();
                List<byte[]> retime = new List<byte[]>();
                HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
                foreach (byte[] member in request.Members)
                {
                    if (!seen.Add(member)) continue;
                    DateTime? current;
                    if (!rows.TryGetValue(member, out current))
                    {
                        absent.Add(member);
                        continue;
                    }

                    if (setsExpire)
                    {
                        if (!current.HasValue || SetToUnixMs(current.Value) != target) retime.Add(member);
                    }
                    else if (current.HasValue && !keepTtl)
                    {
                        retime.Add(member);
                    }
                }

                if (absent.Count == 0 && retime.Count == 0) return result;
                result.Value = true;
                // Adding a member changes the content (D10); only re-timing members changes the version in place.
                if (absent.Count > 0) await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                MemberCountResult added = await Pg.Sets.AddManyWithExpiryAsync(s.Connection, s.Transaction, extent.Id, absent, expires, token).ConfigureAwait(false);
                await Pg.Sets.SetExpiryManyAsync(s.Connection, s.Transaction, extent.Id, retime, expires, token).ConfigureAwait(false);
                if (absent.Count > 0) s.Changed(context.Container, extent, added.Count, added.Bytes, setsExpire ? "sexpire" : "sadd");
                else s.ChangedInPlace(context.Container, extent, added.Count, added.Bytes, setsExpire ? "sexpire" : "sadd");
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetMemberCodesResult> SetMemberExpireAsync(DataTypeContext context, SetMemberExpireRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetMemberCodesResult result = new SetMemberCodesResult();
                long target = SetMemberExpiryMs(request.Expiration, s.NowMs, SetExpireCommandName(request.Expiration.Kind));
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (extent == null)
                {
                    foreach (byte[] member in request.Members) result.Codes.Add(-2);
                    return result;
                }

                Dictionary<byte[], DateTime?> rows = await Pg.Sets.ReadExpiriesAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);
                bool deleting = target <= s.NowMs;
                List<byte[]> chosen = new List<byte[]>();
                HashSet<byte[]> gone = new HashSet<byte[]>(ByteOrder.Instance);
                Dictionary<byte[], long?> state = new Dictionary<byte[], long?>(ByteOrder.Instance);
                foreach (KeyValuePair<byte[], DateTime?> pair in rows) state[pair.Key] = pair.Value.HasValue ? SetToUnixMs(pair.Value.Value) : (long?)null;

                foreach (byte[] member in request.Members)
                {
                    long? current;
                    if (gone.Contains(member) || !state.TryGetValue(member, out current))
                    {
                        result.Codes.Add(-2);
                        continue;
                    }

                    if (!SetExpiryConditionMet(request.Condition, current, target))
                    {
                        result.Codes.Add(0);
                        continue;
                    }

                    if (deleting)
                    {
                        gone.Add(member);
                        chosen.Add(member);
                        result.Codes.Add(2);
                    }
                    else
                    {
                        state[member] = target;
                        chosen.Add(member);
                        result.Codes.Add(1);
                    }
                }

                if (chosen.Count == 0) return result;
                if (deleting)
                {
                    await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                    MemberCountResult removed = await Pg.Sets.RemoveManyAsync(s.Connection, s.Transaction, extent.Id, chosen, token).ConfigureAwait(false);
                    s.Changed(context.Container, extent, -removed.Count, -removed.Bytes, "srem");
                }
                else
                {
                    await Pg.Sets.SetExpiryManyAsync(s.Connection, s.Transaction, extent.Id, chosen, SetFromUnixMs(target), token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, extent, 0, 0, "sexpire");
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetMemberCodesResult> SetMemberPersistAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetMemberCodesResult result = new SetMemberCodesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (extent == null)
                {
                    foreach (byte[] member in request.Members) result.Codes.Add(-2);
                    return result;
                }

                Dictionary<byte[], DateTime?> rows = await Pg.Sets.ReadExpiriesAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);
                List<byte[]> persist = new List<byte[]>();
                HashSet<byte[]> cleared = new HashSet<byte[]>(ByteOrder.Instance);
                foreach (byte[] member in request.Members)
                {
                    DateTime? current;
                    if (!rows.TryGetValue(member, out current)) result.Codes.Add(-2);
                    else if (current.HasValue && cleared.Add(member))
                    {
                        persist.Add(member);
                        result.Codes.Add(1);
                    }
                    else result.Codes.Add(-1);
                }

                if (persist.Count == 0) return result;
                await Pg.Sets.SetExpiryManyAsync(s.Connection, s.Transaction, extent.Id, persist, null, token).ConfigureAwait(false);
                s.ChangedInPlace(context.Container, extent, 0, 0, "spersist");
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetMemberExpiryResult> SetMemberExpiryAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetMemberExpiryResult result = new SetMemberExpiryResult { NowUnixMs = s.NowMs };
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                Dictionary<byte[], DateTime?> rows = extent == null
                    ? new Dictionary<byte[], DateTime?>(ByteOrder.Instance)
                    : await Pg.Sets.ReadExpiriesAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);
                foreach (byte[] member in request.Members)
                {
                    SetMemberExpiry item = new SetMemberExpiry();
                    DateTime? current;
                    if (rows.TryGetValue(member, out current))
                    {
                        item.Exists = true;
                        if (current.HasValue) item.ExpiresUnixMs = SetToUnixMs(current.Value);
                    }

                    result.Members.Add(item);
                }
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-Set-Member-Expiry

        private static long SetMemberExpiryMs(ExpirationSpec spec, long nowMs, string command)
        {
            long ms;
            if (!spec.TryGetUnixMs(nowMs, out ms) || ms > SetCommandParser.MaxMemberExpiryUnixMs) throw new CommandException(RedisErrors.InvalidExpireTime(command));
            return ms;
        }

        private static string SetExpireCommandName(ExpirationKindEnum kind)
        {
            switch (kind)
            {
                case ExpirationKindEnum.Seconds: return "sexpire";
                case ExpirationKindEnum.Milliseconds: return "spexpire";
                case ExpirationKindEnum.UnixSeconds: return "sexpireat";
                default: return "spexpireat";
            }
        }

        private static bool SetExpiryConditionMet(ExpiryConditionEnum condition, long? current, long next)
        {
            switch (condition)
            {
                case ExpiryConditionEnum.IfNoExpiry: return !current.HasValue;
                case ExpiryConditionEnum.IfHasExpiry: return current.HasValue;
                case ExpiryConditionEnum.IfGreater: return current.HasValue && next > current.Value;
                case ExpiryConditionEnum.IfLess: return !current.HasValue || next < current.Value;
                default: return true;
            }
        }

        /// <summary>
        /// The expiry a member stored by <c>SINTERSTORE</c>, <c>SUNIONSTORE</c>, or <c>SDIFFSTORE</c> gets, as Redis
        /// merges it: sources without an expiry are ignored; the nearest of the rest for an intersection, the farthest
        /// for a union, and the first set's for a difference.
        /// </summary>
        private static DateTime? SetStoredExpiry(SetOperationEnum operation, List<Dictionary<byte[], DateTime?>> sources, byte[] member)
        {
            if (operation == SetOperationEnum.Difference)
            {
                DateTime? first;
                return sources.Count > 0 && sources[0].TryGetValue(member, out first) ? first : null;
            }

            DateTime? chosen = null;
            foreach (Dictionary<byte[], DateTime?> source in sources)
            {
                DateTime? candidate;
                if (!source.TryGetValue(member, out candidate) || !candidate.HasValue) continue;
                if (!chosen.HasValue || (operation == SetOperationEnum.Intersect ? candidate.Value < chosen.Value : candidate.Value > chosen.Value)) chosen = candidate;
            }
            return chosen;
        }

        private static DateTime SetFromUnixMs(long ms)
        {
            return DateTime.SpecifyKind(DateTime.UnixEpoch.AddTicks(ms * TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        }

        private static long SetToUnixMs(DateTime utc)
        {
            return (DateTime.SpecifyKind(utc, DateTimeKind.Utc).Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;
        }

        #endregion
    }
}
