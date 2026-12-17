namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Audit events that their callers do not wait for, on the way to the database. One writer stores them in batches, in
    /// turns between the sources (<see cref="AuditQueueSource"/>), so that a flood neither fills the memory nor keeps other
    /// callers from the database. The first event is stored at once. Equal events of the next seconds are stored as one
    /// record that says how many there were. A source over its limit has to wait (<see cref="WaitAsync"/>); events that it
    /// posts anyway are only counted, in one record per kind. Thread-safe.
    /// </summary>
    internal sealed class AuditQueue
    {
        /// <summary>
        /// The description of events that were only counted.
        /// </summary>
        internal const string NotListed = "events that were too many to store one by one";

        private const char _Separator = '\u001f';
        private const int _MaxDescriptionLength = 256;
        private const int _MaxReasonLength = 1024;
        private readonly AuditQueueOptions _Options;
        private readonly Func<IReadOnlyList<AuditRecord>, Task> _Store;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, AuditQueueSource> _Sources = new Dictionary<string, AuditQueueSource>(StringComparer.Ordinal);

        // Sources with ready entries; the first one is next.
        private readonly Queue<AuditQueueSource> _Turns = new Queue<AuditQueueSource>();

        // Stored entries whose repeats are still collected, oldest first.
        private readonly Queue<AuditQueueMark> _Stored = new Queue<AuditQueueMark>();
        private readonly List<TaskCompletionSource> _Drained = new List<TaskCompletionSource>();
        private readonly SemaphoreSlim _Signal = new SemaphoreSlim(0, 1);
        private int _Units = 0;
        private int _Entries = 0;
        private volatile int _Crowded = 0;
        private bool _Running = false;
        private bool _Writing = false;

        internal AuditQueue(AuditQueueOptions options, Func<IReadOnlyList<AuditRecord>, Task> store)
        {
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>
        /// Units that wait to be stored.
        /// </summary>
        internal int Units
        {
            get
            {
                lock (_Sync) return _Units;
            }
        }

        /// <summary>
        /// The source of an event.
        /// </summary>
        /// <param name="tenantId">Tenant, or null.</param>
        /// <param name="address">Client address, or null.</param>
        /// <returns>Name.</returns>
        internal static string SourceOf(string? tenantId, string? address)
        {
            return tenantId != null ? "t:" + tenantId : "a:" + address;
        }

        /// <summary>
        /// Take an event. Never waits and never fails.
        /// </summary>
        /// <param name="record">Event.</param>
        internal void Post(AuditRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            string name = SourceOf(record.TenantId, record.SourceIp);
            string key = KeyOf(record);
            int units = 1 + (record.Details?.Length ?? 0) / 1024;
            lock (_Sync)
            {
                AuditQueueSource? source;
                AuditQueueEntry? entry = null;
                if (_Sources.TryGetValue(name, out source)) source.Entries.TryGetValue(key, out entry);
                if (entry == null)
                {
                    // Over the limits, only the kind and the number remain. Beyond the total, not even the source.
                    if (_Units >= _Options.TotalLimit && source == null) name = "(others)";
                    if (_Units >= _Options.TotalLimit || (source != null && source.Units >= _Options.SourceLimit * 2))
                    {
                        record = Summary(record, name);
                        key = "(others)" + _Separator + record.EventType;
                        units = 1;
                    }

                    if (!_Sources.TryGetValue(name, out source))
                    {
                        source = new AuditQueueSource(name);
                        _Sources[name] = source;
                    }

                    if (!source.Entries.TryGetValue(key, out entry))
                    {
                        entry = new AuditQueueEntry(source, key, units);
                        source.Entries[key] = entry;
                        _Entries++;
                        MakeReady(entry);
                    }
                }

                if (entry.Pending == null)
                {
                    entry.Pending = record;
                    Take(entry);
                }

                entry.Count++;
                entry.LastUtc = record.CreatedUtc;
                if (!_Running)
                {
                    _Running = true;
                    _ = Task.Run(WriteAsync);
                }
            }

            Wake();
        }

        /// <summary>
        /// Wait while a source is over its limit.
        /// </summary>
        /// <param name="tenantId">Tenant, or null.</param>
        /// <param name="address">Client address, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal ValueTask WaitAsync(string? tenantId, string? address, CancellationToken token)
        {
            if (_Crowded == 0) return ValueTask.CompletedTask;
            lock (_Sync)
            {
                AuditQueueSource? source;
                if (!_Sources.TryGetValue(SourceOf(tenantId, address), out source) || source.Room == null) return ValueTask.CompletedTask;
                return new ValueTask(source.Room.Task.WaitAsync(token));
            }
        }

        /// <summary>
        /// Store everything taken so far, also the repeats that are still collected.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task FlushAsync(CancellationToken token)
        {
            TaskCompletionSource drained;
            lock (_Sync)
            {
                while (_Stored.Count > 0) Expire(_Stored.Dequeue().Entry);
                if (_Turns.Count == 0 && !_Writing) return;
                drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _Drained.Add(drained);
            }

            Wake();
            await drained.Task.WaitAsync(token).ConfigureAwait(false);
        }

        private async Task WriteAsync()
        {
            List<AuditRecord> batch = new List<AuditRecord>();
            while (true)
            {
                TimeSpan wait;
                lock (_Sync)
                {
                    _Writing = false;
                    while (_Stored.Count > 0 && Stopwatch.GetElapsedTime(_Stored.Peek().At) >= _Options.Window)
                    {
                        AuditQueueMark mark = _Stored.Dequeue();
                        if (mark.Entry.StoredAt == mark.At) Expire(mark.Entry);
                    }

                    Collect(batch);
                    _Writing = batch.Count > 0;
                    if (!_Writing)
                    {
                        foreach (TaskCompletionSource drained in _Drained) drained.TrySetResult();
                        _Drained.Clear();
                        if (_Stored.Count == 0)
                        {
                            // The next event starts a new writer.
                            _Running = false;
                            return;
                        }
                    }

                    wait = _Stored.Count == 0 ? TimeSpan.Zero : _Options.Window - Stopwatch.GetElapsedTime(_Stored.Peek().At);
                }

                if (batch.Count > 0)
                {
                    await _Store(batch).ConfigureAwait(false);
                    batch.Clear();
                    continue;
                }

                await _Signal.WaitAsync(wait < TimeSpan.Zero ? TimeSpan.Zero : wait + TimeSpan.FromMilliseconds(1)).ConfigureAwait(false);
            }
        }

        private void Collect(List<AuditRecord> batch)
        {
            while (batch.Count < _Options.BatchSize && _Turns.Count > 0)
            {
                AuditQueueSource source = _Turns.Dequeue();
                AuditQueueEntry entry = source.Ready.Dequeue();
                entry.IsReady = false;
                if (source.Ready.Count > 0) _Turns.Enqueue(source);
                batch.Add(Counted(entry));
                entry.Pending = null;
                entry.Count = 0;
                Release(entry);

                // Beyond the limits, repeats are not collected: each is stored.
                if (source.Entries.Count > _Options.SourceLimit || _Entries > _Options.TotalLimit)
                {
                    Forget(entry);
                    continue;
                }

                entry.StoredAt = Stopwatch.GetTimestamp();
                _Stored.Enqueue(new AuditQueueMark(entry, entry.StoredAt));
            }
        }

        private void Expire(AuditQueueEntry entry)
        {
            if (entry.IsReady) return;
            if (entry.Pending != null) MakeReady(entry);
            else Forget(entry);
        }

        private void Forget(AuditQueueEntry entry)
        {
            AuditQueueSource source = entry.Source;
            if (!source.Entries.TryGetValue(entry.Key, out AuditQueueEntry? current) || !ReferenceEquals(current, entry)) return;
            source.Entries.Remove(entry.Key);
            _Entries--;
            if (source.Entries.Count == 0) _Sources.Remove(source.Name);
        }

        private void Take(AuditQueueEntry entry)
        {
            AuditQueueSource source = entry.Source;
            source.Units += entry.Units;
            _Units += entry.Units;
            if (source.Units < _Options.SourceLimit) return;

            // Callers wait for the database from here on, not for the end of the window.
            if (source.Room != null)
            {
                if (!entry.IsReady) MakeReady(entry);
                return;
            }

            source.Room = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _Crowded++;
            foreach (AuditQueueEntry other in source.Entries.Values)
            {
                if (other.Pending != null && !other.IsReady) MakeReady(other);
            }
        }

        private void Release(AuditQueueEntry entry)
        {
            AuditQueueSource source = entry.Source;
            source.Units -= entry.Units;
            _Units -= entry.Units;
            if (source.Room == null || source.Units >= _Options.SourceLimit) return;
            source.Room.TrySetResult();
            source.Room = null;
            _Crowded--;
        }

        private void MakeReady(AuditQueueEntry entry)
        {
            entry.IsReady = true;
            if (entry.Source.Ready.Count == 0) _Turns.Enqueue(entry.Source);
            entry.Source.Ready.Enqueue(entry);
        }

        private void Wake()
        {
            try
            {
                if (_Signal.CurrentCount == 0) _Signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }

        private static AuditRecord Summary(AuditRecord record, string source)
        {
            AuditRecord summary = new AuditRecord();
            summary.EventType = record.EventType;
            summary.Protocol = record.Protocol;
            if (source != "(others)")
            {
                summary.TenantId = record.TenantId;
                if (record.TenantId == null) summary.SourceIp = record.SourceIp;
            }

            summary.StatusDescription = NotListed;
            summary.CreatedUtc = record.CreatedUtc;
            summary.LastUpdateUtc = record.CreatedUtc;
            return summary;
        }

        private static AuditRecord Counted(AuditQueueEntry entry)
        {
            AuditRecord record = entry.Pending!;
            if (entry.Count < 2) return record;
            string suffix = " (" + entry.Count.ToString(CultureInfo.InvariantCulture) + " times, last at " + entry.LastUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + ")";
            if (record.DenialReason != null) record.DenialReason = Append(record.DenialReason, suffix, _MaxReasonLength);
            else if (record.BypassReason != null) record.BypassReason = Append(record.BypassReason, suffix, _MaxReasonLength);
            else record.StatusDescription = Append(record.StatusDescription ?? "repeated", suffix, _MaxDescriptionLength);
            return record;
        }

        private static string Append(string text, string suffix, int limit)
        {
            // The database keeps the start of a longer text, and the count is at the end.
            int room = limit - suffix.Length;
            return (text.Length > room ? text.Substring(0, room) : text) + suffix;
        }

        private static string KeyOf(AuditRecord record)
        {
            string? details = record.Details == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(record.Details)));
            return String.Join(
                _Separator,
                record.EventType.ToString(),
                record.Protocol?.ToString(),
                record.PrincipalId,
                record.SessionId,
                record.SourceIp,
                record.RequestType,
                record.HttpMethod,
                record.UrlPath,
                record.ResourceType,
                record.ResourceId,
                record.AuthenticationResult?.ToString(),
                record.AuthorizationResult?.ToString(),
                record.DenialReason,
                record.BypassReason,
                record.StatusCode?.ToString(CultureInfo.InvariantCulture),
                record.StatusDescription,
                details);
        }
    }
}
