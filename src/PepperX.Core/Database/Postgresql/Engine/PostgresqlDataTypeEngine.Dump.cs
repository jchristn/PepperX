namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// <c>DUMP</c> and <c>RESTORE</c> (<see cref="IDumpEngine"/>, D36) in Durable mode. <c>DUMP</c> reads the whole
    /// value in the command's transaction (strings from their extent file, structured values from their member rows,
    /// with set-member expiries and stream consumer times) and encodes it with <see cref="RdbValueCodec"/>.
    /// <c>RESTORE</c> validates and decodes under the key's advisory lock and writes the value's rows in the same
    /// transaction, replacing any value of any type. The Durable engine keeps no access clock, so <c>IDLETIME</c>
    /// and <c>FREQ</c> are accepted and have no effect.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Dump

        /// <inheritdoc/>
        public Task<DumpResult> DumpAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e == null) return new DumpResult();
                RdbValue value;
                if (e.ValueType == ValueTypeEnum.String)
                {
                    value = RdbValue.FromString(await s.ReadStringAsync(context.Container, e, token).ConfigureAwait(false));
                }
                else
                {
                    ValueEnvelope? envelope = await ReadEnvelopeAsync(s, e, token).ConfigureAwait(false);
                    if (envelope == null) return new DumpResult();
                    RdbStreamMetadata? meta = null;
                    StreamEnvelope? stream = envelope as StreamEnvelope;
                    if (stream != null) meta = await StreamDumpMetadataAsync(s, e, stream, token).ConfigureAwait(false);
                    value = RdbValue.FromEnvelope(envelope, meta);
                    value.KeyName = request.Key;
                }
                return new DumpResult { Payload = new RdbValueCodec { StreamNodeMaxEntries = _Settings.Resp.StreamNodeMaxEntries, StreamNodeMaxBytes = _Settings.Resp.StreamNodeMaxBytes }.Encode(value) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> RestoreAsync(DataTypeContext context, RestoreRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? existing = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                RestorePlan plan = request.Prepare(existing != null, new DateTimeOffset(Converters.AsUtc(s.Now)).ToUnixTimeMilliseconds());
                if (plan.AlreadyExpired)
                {
                    // Redis deletes the key REPLACE named (reported as del) and stores nothing.
                    if (existing != null) await s.RequireShareAsync(existing, FileShareAccessEnum.Write, token).ConfigureAwait(false);
                    if (existing != null) await s.DeleteAsync(context.Container, existing, true, "del", token).ConfigureAwait(false);
                    return new OkResult();
                }

                DateTime? expires = plan.ExpiresUnixMs.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(plan.ExpiresUnixMs.Value, _MaxExpiryUnixMs)).UtcDateTime : (DateTime?)null;
                string? reason = null;
                if (existing != null) reason = existing.ValueType == plan.Value.ValueType ? DumpEvents.Overwritten : DumpEvents.TypeChanged;

                if (plan.Value.ValueType == ValueTypeEnum.String)
                {
                    byte[] bytes = plan.Value.StringValue ?? Array.Empty<byte>();
                    string? hint = IsHyperLogLog(bytes) ? ValueEncodingHints.HyperLogLog : null;
                    Extent written = await s.WriteStringAsync(context.Container, request.Key, bytes, expires, null, hint, DumpEvents.Restore, token).ConfigureAwait(false);
                    s.NameStringEvent(written.Id, DumpEvents.Restore, reason);
                    s.MarkCreated(written.Id);
                    return new OkResult();
                }

                ValueEnvelope envelope = plan.Value.Envelope ?? throw new CommandException(RdbValueCodec.BadDataFormatError);
                TimeSeriesEnvelope? series = envelope as TimeSeriesEnvelope;
                if (series != null)
                {
                    // RedisTimeSeries drops compaction rules and the source key of a restored series.
                    TimeSeriesMeta meta = series.Meta.Clone();
                    meta.Rules.Clear();
                    meta.SourceKey = null;
                    envelope = new TimeSeriesEnvelope { Meta = meta, Samples = series.Samples };
                }

                Extent e = await s.CreateAsync(context.Container, request.Key, envelope.ValueType, expires, false, null, null, token).ConfigureAwait(false);
                // Redis notifies new for every restored key, REPLACE included.
                s.MarkCreated(e.Id);
                MemberCountResult inserted = await InsertEnvelopeAsync(s, e, envelope, token).ConfigureAwait(false);
                if (inserted.Count == 0 && envelope.ValueType != ValueTypeEnum.Stream && envelope.ValueType != ValueTypeEnum.TimeSeries)
                {
                    // Every hash field or set member had already expired: Redis does not load an empty key.
                    throw new CommandException(RdbValueCodec.BadDataFormatError);
                }

                StreamEnvelope? stream = envelope as StreamEnvelope;
                if (stream != null && plan.Value.Stream != null)
                {
                    foreach (RdbStreamConsumer c in plan.Value.Stream.Consumers)
                    {
                        DateTime seen = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(0, c.SeenUnixMs)).UtcDateTime;
                        DateTime? active = c.ActiveUnixMs >= 0 ? DateTimeOffset.FromUnixTimeMilliseconds(c.ActiveUnixMs).UtcDateTime : (DateTime?)null;
                        await Pg.Streams.UpsertConsumerAsync(s.Connection, s.Transaction, e.Id, c.Group, c.Name, seen, active, token).ConfigureAwait(false);
                    }
                }

                StructuredValueCounters counters = await Pg.Structured.TouchAsync(s.Connection, s.Transaction, e.Id, inserted.Count, inserted.Bytes, token).ConfigureAwait(false);
                e.Version = counters.Version;
                e.MemberCount = counters.MemberCount;
                e.MemberBytes = counters.MemberBytes;
                e.SizeBytes = counters.MemberBytes;
                if (e.MemberCount > 0 && (e.ValueType == ValueTypeEnum.Set || e.ValueType == ValueTypeEnum.SortedSet || e.ValueType == ValueTypeEnum.List))
                {
                    // A restored set, sorted set, or list holds the encoding Redis loads it at (M10-06).
                    string? hint = await NextEncodingHintAsync(s, e, e.MemberCount, e.MemberBytes, DumpEvents.Restore, false, token).ConfigureAwait(false);
                    if (hint != null)
                    {
                        await Pg.Structured.SetEncodingHintAsync(s.Connection, s.Transaction, e.Id, hint, token).ConfigureAwait(false);
                        e.EncodingHint = hint;
                    }
                }
                s.QueueEvent(ObjectEventTypeEnum.Written, context.Container, e, DumpEvents.Restore, reason);
                string id = e.Id;
                s.AfterCommit(() => NotifySnapshotAsync(id));
                return new OkResult();
            }, token);
        }

        #endregion

        #region Private-Methods-Dump

        private static readonly long _MaxExpiryUnixMs = new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).ToUnixTimeMilliseconds();

        private static bool IsHyperLogLog(byte[] bytes)
        {
            return bytes.Length >= 4 && bytes[0] == (byte)'H' && bytes[1] == (byte)'Y' && bytes[2] == (byte)'L' && bytes[3] == (byte)'L';
        }

        /// <summary>
        /// Consumer times for a stream's dump, and the envelope's groups without the hidden owner of entries released
        /// with XNACK (the codec writes owner-less pending entries as Redis's NACK list).
        /// </summary>
        private async Task<RdbStreamMetadata> StreamDumpMetadataAsync(PostgresqlEngineSession s, Extent e, StreamEnvelope stream, CancellationToken token)
        {
            RdbStreamMetadata meta = new RdbStreamMetadata();
            foreach (StreamGroupSnapshot g in stream.Groups)
            {
                g.Consumers.RemoveAll(c => c.Length == 0);
                foreach (RdbStreamConsumer c in await Pg.Streams.ReadConsumerTimesAsync(s.Connection, s.Transaction, e.Id, g.Name, token).ConfigureAwait(false))
                {
                    if (c.Name.Length == 0) continue;
                    meta.Consumers.Add(c);
                }
            }
            return meta;
        }

        #endregion
    }
}
