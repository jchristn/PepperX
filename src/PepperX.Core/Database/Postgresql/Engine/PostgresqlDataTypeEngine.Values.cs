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
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Whole-value operations of the Durable engine: envelope reads and replacement (D12) and the version read
    /// behind WATCH (D10).
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Values

        /// <inheritdoc/>
        public Task<ValueReadResult> ValueReadAsync(DataTypeContext context, ValueReadRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                ValueReadResult result = new ValueReadResult();
                if (e == null) return result;
                result.Exists = true;
                result.ValueType = e.ValueType;
                result.Version = e.Version;
                result.ExtentId = e.Id;
                result.ExpiresUtc = e.ExpiresUtc;
                string? shown = ValueEncodingHints.Public(e.EncodingHint);
                result.EncodingHint = String.Equals(shown, ValueEncodingHints.RawString, StringComparison.Ordinal) ? null : shown;
                if (e.ValueType == ValueTypeEnum.String) return result;

                ValueEnvelope? whole = await ReadEnvelopeAsync(s, e, token).ConfigureAwait(false);
                if (whole != null) result.Envelope = ValueEnvelopePager.Page(whole, Math.Max(0, request.Offset), request.Count, request.MaxRenderMembers);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<ValueReadResult> ValueReadVersionAsync(DataTypeContext context, ValueVersionReadRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ValueReadResult result = new ValueReadResult();
                Extent? e = await ResolveVersionAsync(s, context.Container, request.Key, request.VersionId, result, token).ConfigureAwait(false);
                if (e == null) return result;

                result.Exists = true;
                result.ValueType = e.ValueType;
                result.Version = e.Version;
                result.ExtentId = e.Id;
                result.ExpiresUtc = e.ExpiresUtc;
                result.VersionId = e.VersionId;
                string? shown = ValueEncodingHints.Public(e.EncodingHint);
                result.EncodingHint = String.Equals(shown, ValueEncodingHints.RawString, StringComparison.Ordinal) ? null : shown;
                if (e.ValueType == ValueTypeEnum.String) return result;

                // A noncurrent version is an extents row with its own member rows (V23): it reads as a current value does.
                ValueEnvelope? whole = await ReadEnvelopeAsync(s, e, token).ConfigureAwait(false);
                if (whole != null) result.Envelope = ValueEnvelopePager.Page(whole, Math.Max(0, request.Offset), request.Count, request.MaxRenderMembers);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<ValueRestoreVersionResult> ValueRestoreVersionAsync(DataTypeContext context, ValueRestoreVersionRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                ValueRestoreVersionResult result = new ValueRestoreVersionResult();
                Extent? version = await ResolveVersionAsync(s, context.Container, request.Key, request.VersionId, null, token).ConfigureAwait(false);
                if (version == null) return result;
                result.Found = true;
                result.ValueType = version.ValueType;
                if (version.ValueType == ValueTypeEnum.String) return result;

                await s.LoadLabelsAndTagsAsync(version, token).ConfigureAwait(false);

                // Time series (whose compaction rules are rewritten for the key) and vector sets are copied through
                // their envelope, read before the current value is retired; every other type is copied row for row.
                ValueEnvelope? envelope = null;
                if (!PostgresqlStructuredVersionReads.HasRowCopy(version.ValueType))
                {
                    envelope = await ReadEnvelopeAsync(s, version, token).ConfigureAwait(false);
                    if (envelope == null) throw new CommandException("ERR a " + version.ValueType + " version cannot be restored");
                    PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope? series = envelope as PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope;
                    if (series != null)
                    {
                        await PruneSeriesRulesAsync(s, context.Container, request.Key, series, token).ConfigureAwait(false);
                        await CheckSeriesEnvelopeAsync(s, context.Container, request.Key, series, token).ConfigureAwait(false);
                    }
                }

                // The current value is retired by the versioning rules (CreateAsync), as any write retires it. The
                // restored copy never expires, as a restored string does not; its member rows are copied in this
                // transaction, before the retired rows can be reclaimed.
                Extent e = await s.CreateAsync(context.Container, request.Key, version.ValueType, null, false, version.Labels, version.Tags, token).ConfigureAwait(false);
                MemberCountResult copied = envelope != null
                    ? await InsertEnvelopeAsync(s, e, envelope, token).ConfigureAwait(false)
                    : await PostgresqlStructuredVersionReads.CopyMembersAsync(s.Connection, s.Transaction, version, e.Id, s.Now, token).ConfigureAwait(false);
                if (copied.Count == 0 && (version.ValueType == ValueTypeEnum.Hash || version.ValueType == ValueTypeEnum.Set))
                {
                    // Every hash field or set member of the version had expired.
                    await s.DeleteAsync(context.Container, e, false, token).ConfigureAwait(false);
                    return result;
                }
                if (version.EncodingHint != null)
                {
                    await Pg.Structured.SetEncodingHintAsync(s.Connection, s.Transaction, e.Id, version.EncodingHint, token).ConfigureAwait(false);
                    e.EncodingHint = version.EncodingHint;
                }

                StructuredValueCounters counters = await Pg.Structured.TouchAsync(s.Connection, s.Transaction, e.Id, copied.Count, copied.Bytes, token).ConfigureAwait(false);
                e.Version = counters.Version;
                e.MemberCount = counters.MemberCount;
                e.MemberBytes = counters.MemberBytes;
                e.SizeBytes = counters.MemberBytes;
                s.QueueEvent(ObjectEventTypeEnum.Written, context.Container, e, null);
                string id = e.Id;
                s.AfterCommit(() => NotifySnapshotAsync(id));

                result.Restored = true;
                result.ExtentId = e.Id;
                result.VersionId = e.VersionId;
                result.Version = e.Version;
                result.MemberCount = copied.Count;
                result.MemberBytes = copied.Bytes;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<ValueReplaceResult> ValueReplaceAsync(DataTypeContext context, ValueReplaceRequest request, CancellationToken token = default)
        {
            if (request.Envelope == null) throw new ArgumentException("An envelope is required.", nameof(request));
            ValueEnvelope envelope = request.Envelope;
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? existing = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (existing != null && request.NoOverwrite) throw new ObjectAlreadyExistsException(context.Container.Name, request.Key);
                if (request.Condition != null && !request.Condition.IsSatisfiedBy(existing?.Id, existing?.Version ?? 0))
                    throw new ConditionalWriteConflictException(request.Key);

                ValueReplaceResult result = new ValueReplaceResult();
                // An envelope with no members deletes the key, as Redis deletes an emptied collection; a stream is
                // kept while it has consumer groups (T-ENV-49), matching the Memory engine.
                bool emptyStream = envelope is StreamEnvelope se && se.Entries.Count == 0 && se.Groups.Count == 0;
                if ((envelope.PresentCount() == 0 && envelope.ValueType != ValueTypeEnum.Stream && envelope.ValueType != ValueTypeEnum.TimeSeries && !PepperX.Core.DataTypes.Probabilistic.SketchStorage.IsSketchType(envelope.ValueType)) || emptyStream)
                {
                    if (existing != null) await s.DeleteAsync(context.Container, existing, true, token).ConfigureAwait(false);
                    result.Deleted = true;
                    return result;
                }
                if (request.ExpiresUtc.HasValue && request.ExpiresUtc.Value <= s.Now)
                {
                    // An expiry already past: the write happens and the key expires at once.
                    if (existing != null) await s.DeleteAsync(context.Container, existing, true, token).ConfigureAwait(false);
                    result.Deleted = true;
                    return result;
                }

                PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope? series = envelope as PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope;
                if (series != null) await CheckSeriesEnvelopeAsync(s, context.Container, request.Key, series, token).ConfigureAwait(false);
                Extent e = await s.CreateAsync(context.Container, request.Key, envelope.ValueType, request.ExpiresUtc, !request.NoDefaultTtl, request.Labels, request.Tags, token).ConfigureAwait(false);
                MemberCountResult inserted = await InsertEnvelopeAsync(s, e, envelope, token).ConfigureAwait(false);
                if (inserted.Count == 0 && envelope.ValueType != ValueTypeEnum.Stream && envelope.ValueType != ValueTypeEnum.TimeSeries)
                {
                    // Every hash field had already expired.
                    await s.DeleteAsync(context.Container, e, false, token).ConfigureAwait(false);
                    result.Deleted = true;
                    return result;
                }

                StructuredValueCounters counters = await Pg.Structured.TouchAsync(s.Connection, s.Transaction, e.Id, inserted.Count, inserted.Bytes, token).ConfigureAwait(false);
                e.Version = counters.Version;
                e.MemberCount = counters.MemberCount;
                e.MemberBytes = counters.MemberBytes;
                e.SizeBytes = counters.MemberBytes;
                s.QueueEvent(ObjectEventTypeEnum.Written, context.Container, e, null);
                string id = e.Id;
                s.AfterCommit(() => NotifySnapshotAsync(id));

                result.ExtentId = e.Id;
                result.VersionId = e.VersionId;
                result.Version = e.Version;
                result.MemberCount = inserted.Count;
                result.MemberBytes = inserted.Bytes;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeyVersionResult> ValueVersionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e == null) return new KeyVersionResult { ValueType = ValueTypeEnum.String };
                // Every value gets a fresh extent id when it is created, so a watch on a deleted and recreated key
                // never compares as unchanged.
                return new KeyVersionResult { Exists = true, ExtentId = e.Id, Version = e.Version, ValueType = e.ValueType };
            }, token);
        }

        #endregion

        #region Private-Methods-Values

        /// <summary>
        /// A key's version by ID, under the key lock: the current value (when it is live), or a noncurrent row. A
        /// delete marker or an unknown ID returns null; a marker sets <see cref="ValueReadResult.IsDeleteMarker"/> on
        /// <paramref name="report"/> when one is given.
        /// </summary>
        private static async Task<Extent?> ResolveVersionAsync(PostgresqlEngineSession s, DataTypeContainer container, string key, string versionId, ValueReadResult? report, CancellationToken token)
        {
            if (String.IsNullOrEmpty(versionId)) return null;
            Extent? row = await PostgresqlStructuredVersionReads.FindVersionAsync(s.Connection, s.Transaction, container.Id, key, versionId, token).ConfigureAwait(false);
            if (row == null) return null;
            if (row.State == ExtentStateEnum.DeleteMarker || row.IsDeleteMarker)
            {
                if (report != null)
                {
                    report.IsDeleteMarker = true;
                    report.VersionId = row.VersionId;
                }
                return null;
            }
            if (row.State != ExtentStateEnum.Active) return row;

            // The current version reads as the current value does (expiry, lazy member expiry).
            Extent? live = await s.GetAsync(container, key, token).ConfigureAwait(false);
            if (live == null || !String.Equals(live.Id, row.Id, StringComparison.Ordinal)) return null;
            return live;
        }

        /// <summary>
        /// Drop the compaction rules of a series envelope whose destination is no longer a time series (other than the
        /// key itself), so a restored series keeps only the rules it can still feed.
        /// </summary>
        private static async Task PruneSeriesRulesAsync(PostgresqlEngineSession s, DataTypeContainer container, string key, PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope envelope, CancellationToken token)
        {
            List<PepperX.Core.DataTypes.TimeSeries.CompactionRule> rules = envelope.Meta.Rules;
            if (rules.Count == 0) return;
            List<string> dests = new List<string>();
            foreach (PepperX.Core.DataTypes.TimeSeries.CompactionRule r in rules) dests.Add(r.DestinationKey);
            await s.LockMoreAsync(KeyLockOrder.Order(KeyLockOrder.LockIds(container.Id, dests)), token).ConfigureAwait(false);
            List<PepperX.Core.DataTypes.TimeSeries.CompactionRule> kept = new List<PepperX.Core.DataTypes.TimeSeries.CompactionRule>(rules.Count);
            foreach (PepperX.Core.DataTypes.TimeSeries.CompactionRule r in rules)
            {
                if (String.Equals(r.DestinationKey, key, StringComparison.Ordinal)) continue;
                Extent? d = await s.GetAsync(container, r.DestinationKey, token).ConfigureAwait(false);
                if (d != null && d.ValueType == ValueTypeEnum.TimeSeries) kept.Add(r);
            }
            envelope.Meta.Rules = kept;
        }

        /// <summary>
        /// Every live member of a structured value, in the engine's transaction.
        /// </summary>
        private async Task<ValueEnvelope?> ReadEnvelopeAsync(PostgresqlEngineSession s, Extent e, CancellationToken token)
        {
            s.NoteRead(e);
            switch (e.ValueType)
            {
                case ValueTypeEnum.Hash:
                    return new HashEnvelope { Fields = await Pg.Hashes.ReadLiveAtAsync(s.Connection, s.Transaction, e.Id, s.Now, true, token).ConfigureAwait(false) };
                case ValueTypeEnum.List:
                    return new ListEnvelope { Elements = await Pg.Lists.ReadAllAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false) };
                case ValueTypeEnum.Set:
                    {
                        SetEnvelope set = new SetEnvelope();
                        Dictionary<byte[], DateTime?> rows = await Pg.Sets.ReadAllWithExpiryAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                        foreach (KeyValuePair<byte[], DateTime?> row in rows)
                        {
                            set.Members.Add(row.Key);
                            if (row.Value.HasValue) set.MemberExpiries.Add(new SetMemberExpiry(row.Key, row.Value.Value));
                        }
                        return set;
                    }
                case ValueTypeEnum.SortedSet:
                    return new SortedSetEnvelope { Entries = await Pg.SortedSets.ReadAllAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false) };
                case ValueTypeEnum.Stream:
                    return await Pg.Streams.ReadAllAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                case ValueTypeEnum.Json:
                    {
                        byte[]? document = await Pg.Json.ReadAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                        return document == null ? null : new JsonEnvelope { Document = JsonDocumentCodec.StoredText(document) };
                    }
                case ValueTypeEnum.TimeSeries:
                    return await PostgresqlTimeSeriesMethods.ReadEnvelopeAsync(s.Connection, s.Transaction, e.Id, e.ContainerId, e.Key, s.Now, token).ConfigureAwait(false);
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest:
                    return new PepperX.Core.DataTypes.Probabilistic.SketchEnvelope(await LoadSketchAsync(s, e, token).ConfigureAwait(false));
                case ValueTypeEnum.VectorSet:
                    return await Pg.VectorSets.ReadEnvelopeAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                default:
                    return null;
            }
        }

        /// <summary>
        /// Insert an envelope's members into a new value's member rows (hash fields already expired at the command
        /// clock are left out).
        /// </summary>
        private async Task<MemberCountResult> InsertEnvelopeAsync(PostgresqlEngineSession s, Extent e, ValueEnvelope envelope, CancellationToken token)
        {
            switch (envelope)
            {
                case HashEnvelope h:
                    List<HashFieldEntry> live = new List<HashFieldEntry>(h.Fields.Count);
                    foreach (HashFieldEntry f in h.Fields)
                    {
                        if (f.ExpiresUtc.HasValue && f.ExpiresUtc.Value <= s.Now) continue;
                        live.Add(f);
                    }
                    if (live.Count == 0) return new MemberCountResult(0, 0);
                    return await Pg.Hashes.InsertManyAsync(s.Connection, e.Id, live, token).ConfigureAwait(false);
                case ListEnvelope l:
                    return await Pg.Lists.InsertManyAsync(s.Connection, e.Id, l.Elements, token).ConfigureAwait(false);
                case SetEnvelope st:
                    {
                        if (st.MemberExpiries.Count == 0) return await Pg.Sets.InsertManyAsync(s.Connection, e.Id, st.Members, token).ConfigureAwait(false);
                        Dictionary<byte[], DateTime> index = st.ExpiryIndex();
                        Dictionary<byte[], DateTime?> members = new Dictionary<byte[], DateTime?>(st.Members.Count, ByteOrder.Instance);
                        foreach (byte[] m in st.Members)
                        {
                            DateTime at;
                            if (index.TryGetValue(m, out at))
                            {
                                // A member whose expiry has passed at the command clock is left out, as for hash fields.
                                if (at <= s.Now) continue;
                                members[m] = at;
                            }
                            else
                            {
                                members[m] = null;
                            }
                        }
                        if (members.Count == 0) return new MemberCountResult(0, 0);
                        return await Pg.Sets.AddManyEachExpiryAsync(s.Connection, s.Transaction, e.Id, members, token).ConfigureAwait(false);
                    }
                case SortedSetEnvelope z:
                    return await Pg.SortedSets.InsertManyAsync(s.Connection, e.Id, z.Entries, token).ConfigureAwait(false);
                case StreamEnvelope x:
                    return await Pg.Streams.InsertAllAsync(s.Connection, s.Transaction, e.Id, x, token).ConfigureAwait(false);
                case JsonEnvelope j:
                    {
                        JsonValue root = JsonDocumentCodec.Decode(j.Document);
                        byte[] document = JsonDocumentCodec.Encode(root);
                        if (document.LongLength > _MaxJsonDocumentBytes) throw new ObjectTooLargeException(JsonEngineSupport.DocumentTooLargeError);
                        await Pg.Json.WriteAsync(s.Connection, s.Transaction, e.Id, document, token).ConfigureAwait(false);
                        return new MemberCountResult(root.NodeCount(), document.LongLength);
                    }
                case PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope t:
                    return await PostgresqlTimeSeriesMethods.InsertEnvelopeAsync(s.Connection, s.Transaction, e.Id, e.ContainerId, e.Key, t, false, token).ConfigureAwait(false);
                case PepperX.Core.DataTypes.Probabilistic.SketchEnvelope k:
                    return await InsertSketchAsync(s, e, k.Sketch, token).ConfigureAwait(false);
                case VectorSetEnvelope v:
                    return await Pg.VectorSets.InsertEnvelopeAsync(s.Connection, s.Transaction, e.Id, v, token).ConfigureAwait(false);
                default:
                    throw new CommandException("ERR a " + envelope.ValueType + " envelope is not supported in Durable mode yet");
            }
        }

        /// <summary>
        /// A series envelope may name compaction rules only to existing series (other than itself); each such
        /// destination is then fed by this key alone (rules of other series to it are dropped).
        /// </summary>
        private static async Task CheckSeriesEnvelopeAsync(PostgresqlEngineSession s, DataTypeContainer container, string key, PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope envelope, CancellationToken token)
        {
            PepperX.Core.DataTypes.TimeSeries.TimeSeriesMeta meta = PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelopeCodec.RestoreMeta(envelope);
            if (meta.Rules.Count == 0) return;
            List<string> dests = new List<string>();
            foreach (PepperX.Core.DataTypes.TimeSeries.CompactionRule r in meta.Rules) dests.Add(r.DestinationKey);
            await s.LockMoreAsync(KeyLockOrder.Order(KeyLockOrder.LockIds(container.Id, dests)), token).ConfigureAwait(false);
            for (int i = 0; i < dests.Count; i++)
            {
                Extent? d = String.Equals(dests[i], key, StringComparison.Ordinal) ? null : await s.GetAsync(container, dests[i], token).ConfigureAwait(false);
                if (d == null || d.ValueType != ValueTypeEnum.TimeSeries)
                    throw new InvalidValueEnvelopeException("$.Rules[" + i + "].DestinationKey", "the destination must be an existing time series");
                await PostgresqlTimeSeriesMethods.DropRulesToAsync(s.Connection, s.Transaction, container.Id, dests[i], token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
