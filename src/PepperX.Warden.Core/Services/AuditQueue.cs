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
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Audit events that their callers do not wait for, on the way to the database.
    /// <para>
    /// The capacity is divided first into shares (<see cref="AuditQueueSource"/>): one for each tenant's principals, one for
    /// refused attempts on each tenant's keys and users, one for administrators, and one for everyone without a valid
    /// credential. Then it is divided between the callers of a share. The invariants:
    /// </para>
    /// <para>
    /// 1. Every event is counted exactly once, in a record of its own tenant and event type. A summary never mixes two of them.
    /// </para>
    /// <para>
    /// 2. Only a share's own events shorten its records. A share within <see cref="AuditQueueOptions.ShareReserve"/> keeps
    /// every detail whatever the others do, and one within <see cref="AuditQueueOptions.ShareLimit"/> does while all together
    /// are within <see cref="AuditQueueOptions.TotalLimit"/>, which takes many tenants that flood at the same time. In a
    /// share the same holds for a caller, with <see cref="AuditQueueOptions.CallerReserve"/>.
    /// </para>
    /// <para>
    /// 3. What waits is bounded: by the limits of each share, and by the total and the reserves for all of them.
    /// </para>
    /// <para>
    /// 4. Only a caller with too many script changes or permanent version deletes of its own waits, and never for another
    /// share.
    /// </para>
    /// <para>
    /// 5. An event about an existing key or user is stored with that key or user, and with its tenant.
    /// </para>
    /// <para>
    /// One writer stores the records in batches, in turns between the shares and between the callers of each. While the
    /// database does not take records, it keeps them and tries again. Thread-safe.
    /// </para>
    /// </summary>
    internal sealed class AuditQueue
    {
        /// <summary>
        /// The description of events of which only the type was kept.
        /// </summary>
        internal const string NotListed = "events that were too many to store one by one";

        private const string _Others = "(others)";
        private const char _Separator = '\u001f';
        private const int _MaxDescriptionLength = 256;
        private const int _MaxReasonLength = 1024;
        private readonly AuditQueueOptions _Options;
        private readonly Func<IReadOnlyList<AuditRecord>, Task<IReadOnlyList<AuditRecord>>> _Store;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, AuditQueueShare> _Shares = new Dictionary<string, AuditQueueShare>(StringComparer.Ordinal);

        // Shares with ready entries, and shares with entries that a search waits for; the first one is next.
        private readonly Queue<AuditQueueShare> _Turns = new Queue<AuditQueueShare>();
        private readonly Queue<AuditQueueShare> _Urgent = new Queue<AuditQueueShare>();

        // Stored entries whose repeats are still collected, oldest first.
        private readonly Queue<AuditQueueMark> _Stored = new Queue<AuditQueueMark>();
        private readonly Queue<AuditQueueCaller> _Idle = new Queue<AuditQueueCaller>();
        private readonly HashSet<AuditQueueCaller> _Waiting = new HashSet<AuditQueueCaller>();

        // Flushes that wait for the batch that is being stored.
        private readonly List<AuditQueueFlush> _Writing = new List<AuditQueueFlush>();
        private readonly AuditQueueFlushSlot _Flushes = new AuditQueueFlushSlot(null);

        // Completed when the batch that is being stored is. Null when nobody waits for just that.
        private TaskCompletionSource? _Batch = null;
        private readonly SemaphoreSlim _Signal = new SemaphoreSlim(0, 1);

        // Units with details of all shares, and summaries that wait.
        private int _Units = 0;
        private int _Summaries = 0;
        private volatile int _Crowded = 0;
        private bool _Running = false;
        private bool _InFlight = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="options">Limits.</param>
        /// <param name="store">Stores a batch. Returns the records to try again later, because the database does not take records.</param>
        internal AuditQueue(AuditQueueOptions options, Func<IReadOnlyList<AuditRecord>, Task<IReadOnlyList<AuditRecord>>> store)
        {
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>
        /// Units that wait to be stored, with one for each summary.
        /// </summary>
        internal int Units
        {
            get
            {
                lock (_Sync) return _Units + _Summaries;
            }
        }

        /// <summary>
        /// Whether a caller has to wait somewhere.
        /// </summary>
        internal bool IsCrowded
        {
            get
            {
                return _Crowded != 0;
            }
        }

        /// <summary>
        /// Take an event. Never waits and never fails.
        /// </summary>
        /// <param name="record">Event. Its text is cut to the size of the columns.</param>
        internal void Post(AuditRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            int units = 1 + AuditRecordConverter.Fit(record) / 1024;
            AuditQueueSource source = AuditQueueSource.Of(record);
            string key = KeyOf(record);
            lock (_Sync)
            {
                AuditQueueEntry entry = EntryFor(source, record, key);
                if (entry.Pending == null)
                {
                    bool summary = entry.Kind == AuditQueueEntryKindEnum.Summary;
                    entry.Pending = summary ? Summary(record, entry.Caller) : record;
                    entry.Units = summary ? 1 : units;
                    if (entry.StoredAt != 0) entry.Caller.Share.Remembered--;
                    Charge(entry, entry.Units);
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
        /// Wait while a caller has too many script changes and permanent version deletes waiting. Gives up after
        /// <see cref="AuditQueueOptions.MaxWait"/>.
        /// </summary>
        /// <param name="source">Share and caller.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal ValueTask WaitAsync(AuditQueueSource source, CancellationToken token)
        {
            if (_Crowded == 0) return ValueTask.CompletedTask;
            lock (_Sync)
            {
                AuditQueueShare? share;
                AuditQueueCaller? caller;
                if (!_Shares.TryGetValue(source.Share, out share) || !share.Callers.TryGetValue(source.Caller, out caller) || caller.Room == null) return ValueTask.CompletedTask;
                return new ValueTask(RoomAsync(caller.Room.Task, token));
            }
        }

        /// <summary>
        /// Store what was taken so far, also the repeats that are still collected. Events that come later are not waited for.
        /// </summary>
        /// <param name="tenantId">
        /// Only the shares that can hold this tenant's events: its own, refused attempts on its keys, and the administrators'.
        /// They get half of every batch until they are done. Null for every event.
        /// </param>
        /// <param name="token">Cancellation token. Ends the waiting, not the storing.</param>
        /// <returns>Task.</returns>
        internal async Task FlushAsync(string? tenantId, CancellationToken token)
        {
            List<Task> tasks = new List<Task>();
            lock (_Sync)
            {
                if (tenantId == null)
                {
                    tasks.Add(Join(_Flushes));
                }
                else
                {
                    foreach (string name in new string[] { AuditQueueSource.OfTenant(tenantId), AuditQueueSource.OfRefused(tenantId), AuditQueueSource.Administrators })
                    {
                        // Without a share, the events may still be in the batch that is being stored.
                        tasks.Add(_Shares.TryGetValue(name, out AuditQueueShare? share) ? Join(share.Flushes) : _InFlight ? (_Batch ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task : Task.CompletedTask);
                    }
                }
            }

            Wake();
            foreach (Task task in tasks) await task.WaitAsync(token).ConfigureAwait(false);
        }

        private async Task RoomAsync(Task room, CancellationToken token)
        {
            try
            {
                await room.WaitAsync(_Options.MaxWait, token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The database is down or too slow. The caller goes on, and the rest is only counted.
            }
        }

        private AuditQueueEntry EntryFor(AuditQueueSource source, AuditRecord record, string key)
        {
            bool listed = record.EventType == AuditEventTypeEnum.ScriptManaged || record.EventType == AuditEventTypeEnum.ObjectVersionDeleted;
            AuditQueueShare? share;
            if (!_Shares.TryGetValue(source.Share, out share))
            {
                share = new AuditQueueShare(source.Share);
                _Shares[source.Share] = share;
            }

            AuditQueueCaller? caller;
            share.Callers.TryGetValue(source.Caller, out caller);
            bool room = HasRoom(share, caller, listed);
            AuditQueueEntry? entry = null;
            if (caller != null && caller.Entries.TryGetValue(key, out entry) && (entry.Pending != null || room)) return entry;
            if (room && entry == null)
            {
                caller ??= AddCaller(share, source.Caller);
                if (listed) return Add(caller, key, AuditQueueEntryKindEnum.Listed);
                if (TakeDetail(caller, record.EventType)) return Add(caller, key, AuditQueueEntryKindEnum.Detail);
                key = MergedKey("merged", record, record.RequestType);
                if (caller.Entries.TryGetValue(key, out entry)) return entry;
                if (caller.Kinds < _Options.KindLimit) return Add(caller, key, AuditQueueEntryKindEnum.Merged);
            }

            key = MergedKey("summary", record, null);
            if (caller != null && caller.Entries.TryGetValue(key, out entry)) return entry;
            if (share.Summaries < _Options.SummaryLimit) return Add(caller ?? AddCaller(share, source.Caller), key, AuditQueueEntryKindEnum.Summary);

            // Too many callers. One entry for each event type and tenant is left.
            if (!share.Callers.TryGetValue(_Others, out caller)) caller = AddCaller(share, _Others);
            return caller.Entries.TryGetValue(key, out entry) ? entry : Add(caller, key, AuditQueueEntryKindEnum.Summary);
        }

        private bool HasRoom(AuditQueueShare share, AuditQueueCaller? caller, bool listed)
        {
            int shareUnits = listed ? share.Listed : share.Units;
            int callerUnits = caller == null ? 0 : listed ? caller.Listed : caller.Units;
            if (_Units >= _Options.TotalLimit && shareUnits >= _Options.ShareReserve) return false;
            if (callerUnits < _Options.CallerReserve) return shareUnits < _Options.ShareLimit * 2;

            // A caller waits at its limit, and the requests that are under way then are still listed.
            int times = listed ? 2 : 1;
            return callerUnits < _Options.CallerLimit * times && shareUnits < _Options.ShareLimit * times;
        }

        private bool HasToWait(AuditQueueCaller caller)
        {
            return caller.Listed >= _Options.CallerLimit || (caller.Share.Listed >= _Options.ShareLimit && caller.Listed >= _Options.CallerReserve);
        }

        private static AuditQueueCaller AddCaller(AuditQueueShare share, string name)
        {
            AuditQueueCaller caller = new AuditQueueCaller(share, name);
            share.Callers[name] = caller;
            return caller;
        }

        private AuditQueueEntry Add(AuditQueueCaller caller, string key, AuditQueueEntryKindEnum kind)
        {
            AuditQueueEntry entry = new AuditQueueEntry(caller, key, kind);
            caller.Entries[key] = entry;
            if (kind == AuditQueueEntryKindEnum.Merged) caller.Kinds++;
            if (kind == AuditQueueEntryKindEnum.Summary && caller.Name != _Others) caller.Share.Summaries++;
            MakeReady(entry);
            return entry;
        }

        // A part for denials and a part for the rest, so that neither hides the other.
        private bool TakeDetail(AuditQueueCaller caller, AuditEventTypeEnum type)
        {
            if (caller.WindowStart == 0 || Stopwatch.GetElapsedTime(caller.WindowStart) >= _Options.Window)
            {
                caller.WindowStart = Stopwatch.GetTimestamp();
                Array.Clear(caller.Details);
            }

            int part = type == AuditEventTypeEnum.AuthorizationDenied || type == AuditEventTypeEnum.AuthorizationBypass ? 0 : 1;
            if (caller.Details[part] >= _Options.DetailLimit) return false;
            caller.Details[part]++;
            return true;
        }

        private Task Join(AuditQueueFlushSlot slot)
        {
            if (slot.Running != null)
            {
                slot.Next ??= new AuditQueueFlush(slot);
                return slot.Next.Done.Task;
            }

            AuditQueueFlush flush = new AuditQueueFlush(slot);
            Start(flush);
            return flush.Done.Task;
        }

        private void Start(AuditQueueFlush flush)
        {
            flush.Slot.Running = flush;
            if (_InFlight)
            {
                _Writing.Add(flush);
                flush.Remaining++;
            }

            if (flush.Slot.Share != null)
            {
                Mark(flush, flush.Slot.Share);
            }
            else
            {
                foreach (AuditQueueShare share in _Shares.Values) Mark(flush, share);
            }

            if (flush.Remaining == 0) End(flush);
        }

        private void Mark(AuditQueueFlush flush, AuditQueueShare share)
        {
            bool urgent = flush.Slot.Share != null;
            foreach (AuditQueueCaller caller in share.Callers.Values)
            {
                foreach (AuditQueueEntry entry in caller.Entries.Values)
                {
                    if (entry.Pending == null) continue;
                    flush.Remaining++;
                    MakeReady(entry);
                    if (!urgent)
                    {
                        entry.FlushAll = flush;
                        continue;
                    }

                    entry.Flush = flush;
                    if (share.Urgent.Count == 0) _Urgent.Enqueue(share);
                    share.Urgent.Enqueue(entry);
                }
            }
        }

        private void Finish(AuditQueueFlush flush)
        {
            flush.Remaining--;
            if (flush.Remaining == 0) End(flush);
        }

        private void End(AuditQueueFlush flush)
        {
            AuditQueueFlushSlot slot = flush.Slot;
            flush.Done.TrySetResult();
            slot.Running = null;
            AuditQueueFlush? next = slot.Next;
            slot.Next = null;
            if (next != null) Start(next);
            else if (slot.Share != null) Release(slot.Share);
        }

        private async Task WriteAsync()
        {
            List<AuditRecord> batch = new List<AuditRecord>();
            while (true)
            {
                TimeSpan wait = TimeSpan.Zero;
                lock (_Sync)
                {
                    _InFlight = false;
                    _Batch?.TrySetResult();
                    _Batch = null;
                    List<AuditQueueFlush> written = new List<AuditQueueFlush>(_Writing);
                    _Writing.Clear();
                    foreach (AuditQueueFlush flush in written) Finish(flush);
                    while (_Stored.Count > 0 && Stopwatch.GetElapsedTime(_Stored.Peek().At) >= _Options.Window)
                    {
                        AuditQueueMark mark = _Stored.Dequeue();
                        if (mark.Entry.StoredAt != mark.At || mark.Entry.IsReady) continue;
                        if (mark.Entry.Pending != null) MakeReady(mark.Entry);
                        else Forget(mark.Entry);
                    }

                    while (_Idle.Count > 0 && Stopwatch.GetElapsedTime(_Idle.Peek().WindowStart) >= _Options.Window)
                    {
                        AuditQueueCaller caller = _Idle.Dequeue();
                        caller.IsIdle = false;
                        caller.Share.Idle--;
                        Release(caller);
                    }

                    Collect(batch);
                    _InFlight = batch.Count > 0;
                    if (!_InFlight)
                    {
                        if (_Stored.Count == 0 && _Idle.Count == 0)
                        {
                            // The next event starts a new writer.
                            _Running = false;
                            return;
                        }

                        long oldest = _Stored.Count > 0 ? _Stored.Peek().At : Int64.MaxValue;
                        if (_Idle.Count > 0) oldest = Math.Min(oldest, _Idle.Peek().WindowStart);
                        wait = _Options.Window - Stopwatch.GetElapsedTime(oldest);
                    }
                }

                if (batch.Count == 0)
                {
                    await _Signal.WaitAsync(wait < TimeSpan.Zero ? TimeSpan.Zero : wait + TimeSpan.FromMilliseconds(1)).ConfigureAwait(false);
                    continue;
                }

                IReadOnlyList<AuditRecord> rest = await _Store(batch).ConfigureAwait(false);
                while (rest.Count > 0)
                {
                    await Task.Delay(_Options.RetryPause).ConfigureAwait(false);
                    rest = await _Store(rest).ConfigureAwait(false);
                }

                batch = new List<AuditRecord>();
            }
        }

        private void Collect(List<AuditRecord> batch)
        {
            // Half for searches, so that a tenant that searches all the time does not hold up the others.
            while (batch.Count < Math.Max(1, _Options.BatchSize / 2) && TakeUrgent(batch))
            {
            }

            while (batch.Count < _Options.BatchSize && TakeTurn(batch))
            {
            }

            while (batch.Count < _Options.BatchSize && TakeUrgent(batch))
            {
            }

            if (_Waiting.Count == 0) return;
            foreach (AuditQueueCaller caller in _Waiting)
            {
                if (HasToWait(caller)) continue;
                caller.Room?.TrySetResult();
                caller.Room = null;
            }

            _Waiting.RemoveWhere(c => c.Room == null);
            _Crowded = _Waiting.Count;
        }

        private bool TakeUrgent(List<AuditRecord> batch)
        {
            if (!_Urgent.TryDequeue(out AuditQueueShare? share)) return false;
            AuditQueueEntry entry = share.Urgent.Dequeue();
            if (share.Urgent.Count > 0) _Urgent.Enqueue(share);
            Take(entry, batch);
            Release(share);
            return true;
        }

        private bool TakeTurn(List<AuditRecord> batch)
        {
            if (!_Turns.TryDequeue(out AuditQueueShare? share)) return false;
            AuditQueueCaller caller = share.Turns.Dequeue();
            AuditQueueEntry entry = caller.Ready.Dequeue();
            entry.IsQueued = false;
            if (caller.Ready.Count > 0) share.Turns.Enqueue(caller);
            if (share.Turns.Count > 0) _Turns.Enqueue(share);
            Take(entry, batch);
            Release(caller);
            return true;
        }

        private void Take(AuditQueueEntry entry, List<AuditRecord> batch)
        {
            // An urgent entry is in its caller's queue as well.
            if (!entry.IsReady || entry.Pending == null) return;
            AuditQueueShare share = entry.Caller.Share;
            entry.IsReady = false;
            batch.Add(Counted(entry));
            entry.Pending = null;
            entry.Count = 0;
            Charge(entry, -entry.Units);
            if (entry.Flush != null) _Writing.Add(entry.Flush);
            if (entry.FlushAll != null) _Writing.Add(entry.FlushAll);
            entry.Flush = null;
            entry.FlushAll = null;

            // It stays to collect repeats. With very many entries, each repeat is stored instead.
            entry.StoredAt = Stopwatch.GetTimestamp();
            share.Remembered++;
            if (share.Remembered > _Options.ShareLimit && (entry.Kind == AuditQueueEntryKindEnum.Detail || entry.Kind == AuditQueueEntryKindEnum.Listed)) Forget(entry);
            else _Stored.Enqueue(new AuditQueueMark(entry, entry.StoredAt));
        }

        // Only an entry that is stored can be forgotten.
        private void Forget(AuditQueueEntry entry)
        {
            AuditQueueCaller caller = entry.Caller;
            AuditQueueShare share = caller.Share;
            if (!caller.Entries.TryGetValue(entry.Key, out AuditQueueEntry? current) || !ReferenceEquals(current, entry)) return;
            caller.Entries.Remove(entry.Key);
            share.Remembered--;
            if (entry.Kind == AuditQueueEntryKindEnum.Merged) caller.Kinds--;
            if (entry.Kind == AuditQueueEntryKindEnum.Summary && caller.Name != _Others) share.Summaries--;
            Release(caller);
        }

        private void Release(AuditQueueCaller caller)
        {
            if (caller.Entries.Count > 0 || caller.Ready.Count > 0 || caller.IsIdle) return;
            if (caller.WindowStart != 0 && caller.Share.Idle < _Options.SummaryLimit && Stopwatch.GetElapsedTime(caller.WindowStart) < _Options.Window)
            {
                caller.IsIdle = true;
                caller.Share.Idle++;
                _Idle.Enqueue(caller);
                return;
            }

            caller.Share.Callers.Remove(caller.Name);
            Release(caller.Share);
        }

        private void Release(AuditQueueShare share)
        {
            if (share.Callers.Count == 0 && share.Flushes.Running == null && share.Turns.Count == 0 && share.Urgent.Count == 0) _Shares.Remove(share.Name);
        }

        private void Charge(AuditQueueEntry entry, int units)
        {
            AuditQueueCaller caller = entry.Caller;
            if (entry.Kind == AuditQueueEntryKindEnum.Summary)
            {
                _Summaries += units;
                return;
            }

            _Units += units;
            if (entry.Kind != AuditQueueEntryKindEnum.Listed)
            {
                caller.Units += units;
                caller.Share.Units += units;
                return;
            }

            caller.Listed += units;
            caller.Share.Listed += units;
            if (units < 0 || !HasToWait(caller)) return;
            if (caller.Room != null)
            {
                MakeReady(entry);
                return;
            }

            // The caller waits for the database from here on, not for the end of the window.
            caller.Room = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _Waiting.Add(caller);
            _Crowded = _Waiting.Count;
            foreach (AuditQueueEntry other in caller.Entries.Values)
            {
                if (other.Kind == AuditQueueEntryKindEnum.Listed && other.Pending != null) MakeReady(other);
            }
        }

        private void MakeReady(AuditQueueEntry entry)
        {
            entry.IsReady = true;
            if (entry.IsQueued) return;
            AuditQueueCaller caller = entry.Caller;
            AuditQueueShare share = caller.Share;
            entry.IsQueued = true;
            if (share.Turns.Count == 0) _Turns.Enqueue(share);
            if (caller.Ready.Count == 0) share.Turns.Enqueue(caller);
            caller.Ready.Enqueue(entry);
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

        private static AuditRecord Summary(AuditRecord record, AuditQueueCaller caller)
        {
            AuditRecord summary = new AuditRecord();
            summary.EventType = record.EventType;
            summary.TenantId = record.TenantId;
            if (caller.Name != _Others)
            {
                summary.PrincipalType = record.PrincipalType;
                summary.AuthenticationResult = record.AuthenticationResult;
                summary.AuthScheme = record.AuthScheme;
                summary.PrincipalId = record.PrincipalId;
                summary.UserId = record.UserId;
                summary.CredentialId = record.CredentialId;
                if (caller.Share.Name == AuditQueueSource.Anonymous) summary.SourceIp = record.SourceIp;
                if (caller.Share.Name == AuditQueueSource.OfRefused(null))
                {
                    summary.ResourceType = record.ResourceType;
                    summary.ResourceId = record.ResourceId;
                }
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
            string what = entry.Kind == AuditQueueEntryKindEnum.Merged ? " times, also with other details, last at " : " times, last at ";
            string suffix = " (" + entry.Count.ToString(CultureInfo.InvariantCulture) + what + entry.LastUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + ")";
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

        private static string MergedKey(string kind, AuditRecord record, string? operation)
        {
            return String.Join(_Separator, kind, record.EventType.ToString(), record.TenantId, operation);
        }

        private static string KeyOf(AuditRecord record)
        {
            string text = String.Join(
                _Separator,
                record.EventType.ToString(),
                record.Protocol?.ToString(),
                record.TenantId,
                record.PrincipalId,
                record.UserId,
                record.CredentialId,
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
                record.Details);
            return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }
    }
}
