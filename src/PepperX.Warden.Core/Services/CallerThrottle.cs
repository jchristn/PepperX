namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Throttles a caller that is refused too often (<see cref="CallerThrottleOptions"/>). A caller is what the audit queue
    /// divides its room by (<see cref="AuditQueueSource"/>): the principal, the key or user that was tried, or the client
    /// address. More than <see cref="CallerThrottleOptions.Refusals"/> refusals within <see cref="CallerThrottleOptions.Window"/>
    /// throttle it for <see cref="CallerThrottleOptions.Period"/>; its requests do not extend that, so a key that several clients
    /// share works again after it. Refusals of a presigned URL or an upload form count against that key from that client address
    /// only: whoever holds the URL can cause them, and must not shut out the key. A throttled request is refused without being
    /// evaluated, and only counted: one record per caller and throttle, and one more for each
    /// <see cref="CallerThrottleOptions.RecordInterval"/> it lasts, has their number. Per replica. Thread-safe.
    /// </summary>
    internal sealed class CallerThrottle
    {
        /// <summary>
        /// Whether any caller is throttled now.
        /// </summary>
        internal bool IsThrottling
        {
            get
            {
                return Volatile.Read(ref _Throttled) > 0;
            }
        }

        /// <summary>
        /// Callers counted now.
        /// </summary>
        internal int Callers
        {
            get
            {
                return _Callers.Count;
            }
        }

        /// <summary>
        /// The denial reason of a throttle record.
        /// </summary>
        internal const string ThrottledDenial = "throttled";

        private const int _MaxTypes = 16;
        private static readonly TimeSpan _Tick = TimeSpan.FromSeconds(1);
        private readonly CallerThrottleOptions _Options;
        private readonly Action<AuditRecord> _Emit;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, CallerThrottleEntry> _Callers = new ConcurrentDictionary<string, CallerThrottleEntry>(StringComparer.Ordinal);
        private readonly object _TimerLock = new object();
        private Timer? _Timer = null;
        private int _Throttled = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="options">Options.</param>
        /// <param name="emit">Receives the throttle records.</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="emit"/> is null.</exception>
        internal CallerThrottle(CallerThrottleOptions options, Action<AuditRecord> emit, Func<DateTime>? clock = null)
        {
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            _Emit = emit ?? throw new ArgumentNullException(nameof(emit));
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// Whether a record is a refusal that counts toward the throttle.
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <returns>True for a denial, a failed authentication, a tenant conflict, an expired session, or a rate-limited
        /// attempt.</returns>
        internal static bool IsRefusal(AuditEventTypeEnum eventType)
        {
            return eventType == AuditEventTypeEnum.AuthorizationDenied
                || eventType == AuditEventTypeEnum.AuthFailure
                || eventType == AuditEventTypeEnum.TenantConflict
                || eventType == AuditEventTypeEnum.SessionExpired
                || eventType == AuditEventTypeEnum.RateLimited;
        }

        /// <summary>
        /// Count a record of a refused request against its caller.
        /// </summary>
        /// <param name="record">The record.</param>
        internal void Refused(AuditRecord record)
        {
            if (_Options.Refusals <= 0 || !IsRefusal(record.EventType)) return;
            if (record.DenialReason == ThrottledDenial) return;
            string key = Key(record);
            while (true)
            {
                CallerThrottleEntry? entry = Find(key, true);
                if (entry == null) return;
                if (Count(entry, out AuditRecord? ended))
                {
                    if (ended != null) _Emit(ended);
                    if (Volatile.Read(ref _Timer) == null) Start();
                    return;
                }
            }
        }

        /// <summary>
        /// The name of a request's caller, for <see cref="IsThrottled"/>.
        /// </summary>
        /// <param name="request">The request as an audit record would have it.</param>
        /// <returns>Key.</returns>
        internal static string Key(AuditRecord request)
        {
            AuditQueueSource source = AuditQueueSource.Of(request);
            string key = source.Share + "\n" + source.Caller;
            return request.IsDelegated ? key + "\nurl:" + (AddressGroup.Of(request.SourceIp) ?? "(unknown)") : key;
        }

        /// <summary>
        /// Whether a caller is throttled now. Counts nothing.
        /// </summary>
        /// <param name="key">The caller, from <see cref="Key"/>.</param>
        /// <returns>True when its next request would be refused.</returns>
        internal bool IsThrottled(string key)
        {
            if (!IsThrottling) return false;
            CallerThrottleEntry? entry = Find(key, false);
            if (entry == null) return false;
            DateTime now = _Clock();
            lock (entry)
            {
                return entry.Throttled && !IsOver(entry, now);
            }
        }

        /// <summary>
        /// Check a request against the throttle of its caller. A throttled request is counted.
        /// </summary>
        /// <param name="request">The request as an audit record would have it (its caller and fields).</param>
        /// <returns>The time until the throttle ends, or null when the caller is not throttled.</returns>
        internal TimeSpan? Check(AuditRecord request)
        {
            if (!IsThrottling) return null;
            CallerThrottleEntry? entry = Find(Key(request), false);
            if (entry == null) return null;
            DateTime now = _Clock();
            lock (entry)
            {
                if (!entry.Throttled || IsOver(entry, now)) return null;
                if (entry.Skipped == 0)
                {
                    entry.FirstUtc = now;
                    entry.Sample = request;
                }

                entry.Skipped++;
                entry.LastUtc = now;
                if (!String.IsNullOrEmpty(request.RequestType) && entry.Types.Count < _MaxTypes) entry.Types.Add(request.RequestType);
                return entry.UntilUtc - now;
            }
        }

        /// <summary>
        /// End the throttles whose time is over and write their records, write a record for each throttle that has lasted
        /// <see cref="CallerThrottleOptions.RecordInterval"/> since its last, and forget callers with nothing to count.
        /// </summary>
        /// <param name="final">Also write the records of throttles that go on, because the process ends.</param>
        internal void Sweep(bool final = false)
        {
            DateTime now = _Clock();
            List<AuditRecord> records = new List<AuditRecord>();
            foreach (KeyValuePair<string, CallerThrottleEntry> pair in _Callers)
            {
                CallerThrottleEntry entry = pair.Value;
                lock (entry)
                {
                    if (entry.Throttled)
                    {
                        if (IsOver(entry, now))
                        {
                            AuditRecord? ended = End(entry);
                            if (ended != null) records.Add(ended);
                            entry.Removed = true;
                            _Callers.TryRemove(pair);
                        }
                        else if (entry.Skipped > 0 && (final || now - entry.FirstUtc >= _Options.RecordInterval))
                        {
                            records.Add(Summarize(entry));
                        }
                    }
                    else if (now < entry.WindowStartUtc || now - entry.WindowStartUtc > _Options.Window)
                    {
                        entry.Removed = true;
                        _Callers.TryRemove(pair);
                    }
                }
            }

            foreach (AuditRecord record in records) _Emit(record);
            if (_Callers.IsEmpty) Stop();
        }

        // A throttle that would last longer than its period was set before the clock was turned back.
        private bool IsOver(CallerThrottleEntry entry, DateTime now)
        {
            return now >= entry.UntilUtc || entry.UntilUtc - now > _Options.Period;
        }

        // False when the entry was forgotten meanwhile: the refusal belongs on a new one.
        private bool Count(CallerThrottleEntry entry, out AuditRecord? ended)
        {
            ended = null;
            DateTime now = _Clock();
            lock (entry)
            {
                if (entry.Removed) return false;
                if (entry.Throttled)
                {
                    if (!IsOver(entry, now)) return true;
                    ended = End(entry);
                }

                if (now < entry.WindowStartUtc || now - entry.WindowStartUtc > _Options.Window)
                {
                    entry.WindowStartUtc = now;
                    entry.Refusals = 0;
                }

                entry.Refusals++;
                if (entry.Refusals > _Options.Refusals)
                {
                    entry.Throttled = true;
                    entry.UntilUtc = now + _Options.Period;
                    entry.Refusals = 0;
                    Interlocked.Increment(ref _Throttled);
                }

                return true;
            }
        }

        private CallerThrottleEntry? Find(string key, bool create)
        {
            CallerThrottleEntry? entry;
            if (_Callers.TryGetValue(key, out entry)) return entry;
            if (!create || _Callers.Count >= _Options.MaxCallers) return null;
            return _Callers.GetOrAdd(key, (string k) => new CallerThrottleEntry());
        }

        private AuditRecord? End(CallerThrottleEntry entry)
        {
            AuditRecord? record = entry.Skipped > 0 ? Summarize(entry) : null;
            entry.Throttled = false;
            entry.Refusals = 0;
            entry.WindowStartUtc = DateTime.MinValue;
            Interlocked.Decrement(ref _Throttled);
            return record;
        }

        private AuditRecord Summarize(CallerThrottleEntry entry)
        {
            AuditRecord sample = entry.Sample!;
            AuditRecord record = new AuditRecord();
            record.EventType = AuditEventTypeEnum.RateLimited;
            record.RequestId = sample.RequestId;
            record.CorrelationId = sample.CorrelationId;
            record.Protocol = sample.Protocol;
            record.AuthScheme = sample.AuthScheme;
            record.PrincipalType = sample.PrincipalType;
            record.PrincipalId = sample.PrincipalId;
            record.SessionId = sample.SessionId;
            record.TenantId = sample.TenantId;
            record.Details = sample.Details;
            record.UserId = sample.UserId;
            record.CredentialId = sample.CredentialId;
            record.SourceIp = sample.SourceIp;
            record.AuthenticationResult = sample.AuthenticationResult;
            if (sample.ResourceType == AuditRecordFactory.AdministratorResource)
            {
                record.ResourceType = sample.ResourceType;
                record.ResourceId = sample.ResourceId;
            }

            record.StatusCode = 429;
            record.DenialReason = ThrottledDenial;
            record.StatusDescription = entry.Skipped.ToString(CultureInfo.InvariantCulture) + " requests refused unevaluated while throttled, after more than "
                + _Options.Refusals.ToString(CultureInfo.InvariantCulture) + " refusals in " + Seconds(_Options.Window) + " seconds; first at "
                + Time(entry.FirstUtc) + ", last at " + Time(entry.LastUtc) + "; request types: "
                + (entry.Types.Count == 0 ? "unknown" : String.Join(", ", entry.Types));
            record.CreatedUtc = DateTime.UtcNow;
            record.LastUpdateUtc = record.CreatedUtc;
            entry.Skipped = 0;
            entry.Types.Clear();
            entry.Sample = null;
            return record;
        }

        private static string Seconds(TimeSpan span)
        {
            return span.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string Time(DateTime utc)
        {
            return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        private void Start()
        {
            lock (_TimerLock)
            {
                if (_Timer != null) return;
                Volatile.Write(ref _Timer, new Timer(OnTick, null, _Tick, _Tick));
            }
        }

        private void Stop()
        {
            lock (_TimerLock)
            {
                if (_Timer == null || !_Callers.IsEmpty) return;
                _Timer.Dispose();
                Volatile.Write(ref _Timer, null);

                // A caller counted since the check has seen the old timer.
                if (!_Callers.IsEmpty) Volatile.Write(ref _Timer, new Timer(OnTick, null, _Tick, _Tick));
            }
        }

        private void OnTick(object? state)
        {
            try
            {
                Sweep();
            }
            catch (Exception)
            {
                // A failed sweep is repeated on the next tick.
            }
        }
    }
}
