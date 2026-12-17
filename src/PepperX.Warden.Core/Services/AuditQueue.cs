namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Audit events that their callers do not wait for, on the way to the database. Every event counts against its caller
    /// (<see cref="AuditQueueCaller"/>): the principal, or the address of a request without one, never the tenant that a
    /// request names. A caller gets a number of different events per window listed. Further ones are merged by kind, so a
    /// flood needs a bounded number of records and nobody has to wait for it. Only script changes and permanent version
    /// deletes are always listed, and a caller with too many of those waits. One writer stores the
    /// records in batches, in turns between the callers. While the database does not answer it keeps them and tries again.
    /// Thread-safe.
    /// </summary>
    internal sealed class AuditQueue
    {
        /// <summary>
        /// The description of events of which only the type was kept.
        /// </summary>
        internal const string NotListed = "events that were too many to store one by one";

        private const string _Addresses = "(addresses)";
        private const char _Separator = '\u001f';
        private const int _MaxDescriptionLength = 256;
        private const int _MaxReasonLength = 1024;
        private readonly AuditQueueOptions _Options;
        private readonly Func<IReadOnlyList<AuditRecord>, Task<IReadOnlyList<AuditRecord>>> _Store;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, AuditQueueCaller> _Callers = new Dictionary<string, AuditQueueCaller>(StringComparer.Ordinal);

        // Callers with ready entries; the first one is next. Entries that a search waits for go before them.
        private readonly Queue<AuditQueueCaller> _Turns = new Queue<AuditQueueCaller>();
        private readonly Queue<AuditQueueEntry> _Urgent = new Queue<AuditQueueEntry>();

        // Stored entries whose repeats are still collected, oldest first.
        private readonly Queue<AuditQueueMark> _Stored = new Queue<AuditQueueMark>();
        private readonly HashSet<AuditQueueCaller> _Waiting = new HashSet<AuditQueueCaller>();

        // Flushes that wait for the batch that is being stored.
        private readonly List<AuditQueueFlush> _Writing = new List<AuditQueueFlush>();
        private readonly SemaphoreSlim _Signal = new SemaphoreSlim(0, 1);
        private int _AnonymousUnits = 0;
        private int _KnownUnits = 0;
        private int _ListedUnits = 0;
        private int _AnonymousCallers = 0;
        private int _Entries = 0;
        private volatile int _Crowded = 0;
        private bool _Running = false;
        private bool _InFlight = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="options">Limits.</param>
        /// <param name="store">Stores a batch. Returns the records to try again later, because the database does not answer.</param>
        internal AuditQueue(AuditQueueOptions options, Func<IReadOnlyList<AuditRecord>, Task<IReadOnlyList<AuditRecord>>> store)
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
                lock (_Sync) return _AnonymousUnits + _KnownUnits + _ListedUnits;
            }
        }

        /// <summary>
        /// Take an event. Never waits and never fails.
        /// </summary>
        /// <param name="record">Event. Its text is cut to the size of the columns.</param>
        internal void Post(AuditRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            int length = AuditRecordConverter.Fit(record);
            bool anonymous;
            string name = CallerOf(record, out anonymous);
            string key = KeyOf(record);
            bool listed = record.EventType == AuditEventTypeEnum.ScriptManaged || record.EventType == AuditEventTypeEnum.ObjectVersionDeleted;
            lock (_Sync)
            {
                AuditQueueCaller caller = Caller(name, anonymous);
                AuditQueueEntry? entry;
                if (!caller.Entries.TryGetValue(key, out entry)) entry = Add(caller, record, key, listed);
                if (entry.Pending == null)
                {
                    entry.Pending = entry.IsTypeOnly ? Summary(record, caller) : record;
                    entry.Units = entry.IsTypeOnly ? 1 : 1 + length / 1024;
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
        /// Wait while a principal has too many events waiting that are never merged. Gives up after
        /// <see cref="AuditQueueOptions.MaxWait"/>.
        /// </summary>
        /// <param name="principalId">Principal, or null for none, which never waits.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal ValueTask WaitAsync(string? principalId, CancellationToken token)
        {
            if (_Crowded == 0 || principalId == null) return ValueTask.CompletedTask;
            lock (_Sync)
            {
                AuditQueueCaller? caller;
                if (!_Callers.TryGetValue("p:" + principalId, out caller) || caller.Room == null) return ValueTask.CompletedTask;
                return new ValueTask(WaitAsync(caller.Room.Task, token));
            }
        }

        /// <summary>
        /// Store what was taken so far, also the repeats that are still collected. Events that come later are not waited for.
        /// </summary>
        /// <param name="tenantId">Only this tenant's events, and before all others. Null for every event.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task FlushAsync(string? tenantId, CancellationToken token)
        {
            AuditQueueFlush flush = new AuditQueueFlush();
            lock (_Sync)
            {
                foreach (AuditQueueCaller caller in _Callers.Values)
                {
                    foreach (AuditQueueEntry entry in caller.Entries.Values)
                    {
                        if (entry.Pending == null || (tenantId != null && !String.Equals(entry.Pending.TenantId, tenantId, StringComparison.Ordinal))) continue;
                        entry.Flushes ??= new List<AuditQueueFlush>();
                        entry.Flushes.Add(flush);
                        flush.Remaining++;
                        if (tenantId != null) _Urgent.Enqueue(entry);
                        if (!entry.IsReady) MakeReady(entry);
                    }
                }

                if (_InFlight)
                {
                    _Writing.Add(flush);
                    flush.Remaining++;
                }

                if (flush.Remaining == 0) return;
            }

            Wake();
            await flush.Done.Task.WaitAsync(token).ConfigureAwait(false);
        }

        private async Task WaitAsync(Task room, CancellationToken token)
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

        private AuditQueueCaller Caller(string name, bool anonymous)
        {
            AuditQueueCaller? caller;
            if (_Callers.TryGetValue(name, out caller)) return caller;
            if (anonymous && _AnonymousCallers >= _Options.AnonymousLimit)
            {
                name = _Addresses;
                if (_Callers.TryGetValue(name, out caller)) return caller;
            }

            caller = new AuditQueueCaller(name, anonymous);
            _Callers[name] = caller;
            if (anonymous) _AnonymousCallers++;
            return caller;
        }

        private AuditQueueEntry Add(AuditQueueCaller caller, AuditRecord record, string key, bool listed)
        {
            AuditQueueEntryKindEnum kind = listed ? AuditQueueEntryKindEnum.Listed : AuditQueueEntryKindEnum.Detail;
            bool full = caller.IsAnonymous ? _AnonymousUnits >= _Options.AnonymousLimit : _KnownUnits >= _Options.TotalLimit;
            bool typeOnly = false;
            if (caller.Name == _Addresses) full = true;
            if (listed ? IsOver(caller, 2) : full || !TakeDetail(caller, record.EventType))
            {
                kind = AuditQueueEntryKindEnum.Merged;
                typeOnly = listed || full;
                key = MergedKey(record, typeOnly);
                AuditQueueEntry? merged;
                if (caller.Entries.TryGetValue(key, out merged)) return merged;
                if (!typeOnly && caller.Kinds >= _Options.KindLimit)
                {
                    typeOnly = true;
                    key = MergedKey(record, true);
                    if (caller.Entries.TryGetValue(key, out merged)) return merged;
                }

                caller.Kinds++;
            }

            AuditQueueEntry entry = new AuditQueueEntry(caller, key, kind, typeOnly);
            caller.Entries[key] = entry;
            _Entries++;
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

        private bool IsOver(AuditQueueCaller caller, int times)
        {
            return caller.Listed >= _Options.ListedLimit * times || (_ListedUnits >= _Options.TotalLimit * times && caller.Listed >= _Options.ReservedShare * times);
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
                    foreach (AuditQueueFlush flush in _Writing) Finish(flush);
                    _Writing.Clear();
                    while (_Stored.Count > 0 && Stopwatch.GetElapsedTime(_Stored.Peek().At) >= _Options.Window)
                    {
                        AuditQueueMark mark = _Stored.Dequeue();
                        if (mark.Entry.StoredAt != mark.At || mark.Entry.IsReady) continue;
                        if (mark.Entry.Pending != null) MakeReady(mark.Entry);
                        else Forget(mark.Entry);
                    }

                    Collect(batch);
                    _InFlight = batch.Count > 0;
                    if (!_InFlight)
                    {
                        if (_Stored.Count == 0)
                        {
                            // The next event starts a new writer.
                            _Running = false;
                            return;
                        }

                        wait = _Options.Window - Stopwatch.GetElapsedTime(_Stored.Peek().At);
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
            while (batch.Count < _Options.BatchSize)
            {
                AuditQueueEntry? entry;
                if (!_Urgent.TryDequeue(out entry))
                {
                    AuditQueueCaller? caller;
                    if (!_Turns.TryDequeue(out caller)) break;
                    entry = caller.Ready.Dequeue();
                    if (caller.Ready.Count > 0) _Turns.Enqueue(caller);
                }

                // An urgent entry is in its caller's queue as well.
                if (!entry.IsReady || entry.Pending == null) continue;
                entry.IsReady = false;
                batch.Add(Counted(entry));
                entry.Pending = null;
                entry.Count = 0;
                Charge(entry, -entry.Units);
                if (entry.Flushes != null) _Writing.AddRange(entry.Flushes);
                entry.Flushes = null;

                // With very many entries, repeats are not collected: each is stored.
                if (entry.Kind != AuditQueueEntryKindEnum.Merged && (_Entries > _Options.TotalLimit || entry.Caller.Entries.Count > _Options.ListedLimit))
                {
                    Forget(entry);
                    continue;
                }

                entry.StoredAt = Stopwatch.GetTimestamp();
                _Stored.Enqueue(new AuditQueueMark(entry, entry.StoredAt));
            }

            if (_Waiting.Count == 0) return;
            foreach (AuditQueueCaller caller in _Waiting)
            {
                if (IsOver(caller, 1)) continue;
                caller.Room?.TrySetResult();
                caller.Room = null;
            }

            _Waiting.RemoveWhere(c => c.Room == null);
            _Crowded = _Waiting.Count;
        }

        private void Forget(AuditQueueEntry entry)
        {
            AuditQueueCaller caller = entry.Caller;
            if (!caller.Entries.TryGetValue(entry.Key, out AuditQueueEntry? current) || !ReferenceEquals(current, entry)) return;
            caller.Entries.Remove(entry.Key);
            _Entries--;
            if (entry.Kind == AuditQueueEntryKindEnum.Merged) caller.Kinds--;
            if (caller.Entries.Count > 0) return;
            _Callers.Remove(caller.Name);
            if (caller.IsAnonymous) _AnonymousCallers--;
        }

        private void Charge(AuditQueueEntry entry, int units)
        {
            AuditQueueCaller caller = entry.Caller;
            if (entry.Kind != AuditQueueEntryKindEnum.Listed)
            {
                if (caller.IsAnonymous) _AnonymousUnits += units;
                else _KnownUnits += units;
                return;
            }

            caller.Listed += units;
            _ListedUnits += units;
            if (units < 0 || !IsOver(caller, 1)) return;
            if (caller.Room != null)
            {
                if (!entry.IsReady) MakeReady(entry);
                return;
            }

            // The caller waits for the database from here on, not for the end of the window.
            caller.Room = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _Waiting.Add(caller);
            _Crowded = _Waiting.Count;
            foreach (AuditQueueEntry other in caller.Entries.Values)
            {
                if (other.Kind == AuditQueueEntryKindEnum.Listed && other.Pending != null && !other.IsReady) MakeReady(other);
            }
        }

        private void MakeReady(AuditQueueEntry entry)
        {
            entry.IsReady = true;
            if (entry.Caller.Ready.Count == 0) _Turns.Enqueue(entry.Caller);
            entry.Caller.Ready.Enqueue(entry);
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

        private static void Finish(AuditQueueFlush flush)
        {
            flush.Remaining--;
            if (flush.Remaining == 0) flush.Done.TrySetResult();
        }

        private static string CallerOf(AuditRecord record, out bool anonymous)
        {
            anonymous = false;
            if (record.AuthenticationResult == AuthenticationResultEnum.Success && record.PrincipalId != null) return "p:" + record.PrincipalId;
            if (record.SourceIp == null && record.RequestId == null) return "(system)";
            anonymous = true;
            IPAddress? address;
            if (!IPAddress.TryParse(record.SourceIp, out address)) return "a:" + record.SourceIp;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return "a:" + address;

            // Whoever has one IPv6 address has all of its /64 network.
            return "a:" + Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8)) + "/64";
        }

        private static AuditRecord Summary(AuditRecord record, AuditQueueCaller caller)
        {
            AuditRecord summary = new AuditRecord();
            summary.EventType = record.EventType;
            summary.Protocol = record.Protocol;
            if (caller.Name != _Addresses)
            {
                summary.TenantId = record.TenantId;
                summary.SourceIp = record.SourceIp;
                summary.AuthenticationResult = record.AuthenticationResult;
            }

            if (!caller.IsAnonymous)
            {
                summary.PrincipalType = record.PrincipalType;
                summary.PrincipalId = record.PrincipalId;
                summary.UserId = record.UserId;
                summary.CredentialId = record.CredentialId;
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
            string what = entry.Kind == AuditQueueEntryKindEnum.Merged && record.StatusDescription != NotListed ? " times, also with other details, last at " : " times, last at ";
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

        // The tenant is part of it, because one address may try the access keys of several.
        private static string MergedKey(AuditRecord record, bool typeOnly)
        {
            return String.Join(_Separator, "merged", record.EventType.ToString(), typeOnly ? null : record.TenantId, typeOnly ? null : record.RequestType);
        }

        private static string KeyOf(AuditRecord record)
        {
            string text = String.Join(
                _Separator,
                record.EventType.ToString(),
                record.Protocol?.ToString(),
                record.TenantId,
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
                record.Details);
            return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }
    }
}
