namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The audit store's service handle (W6.1, W6.2; <c>AUTHENTICATION.md</c>, Audit Store API). The <c>Record</c> methods
    /// store a record before they return. The <c>Post</c> methods do not wait: a queue stores the records in batches, and
    /// equal events of a few seconds as one record that says how many there were. A caller refused too often is throttled
    /// (<see cref="Throttled"/>), so its further requests are counted in one record instead of one each.
    /// Script changes are listed one by one, so a principal that makes them without end waits for the store
    /// (<see cref="WaitAsync"/>). While the database does not answer, queued records are kept. No method throws for a
    /// store failure: they log it and count it on <c>warden_audit_write_errors_total</c>, so an audit outage cannot turn a
    /// denial into an error. Search and bulk delete store what is queued first. Read and delete methods come in tenant-scoped
    /// form, which never sees another tenant's records nor null-tenant records, and in explicit system form for system
    /// administrators. Thread-safe.
    /// </summary>
    public class AuditService
    {
        private const string _Header = "[AuditService] ";
        private const int _FlushLimitMs = 5000;
        private readonly DatabaseDriverBase _Database;
        private readonly LoggingModule? _Logging;
        private readonly AuditQueue _Queue;
        private readonly CallerThrottle _Throttle;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <param name="options">Limits of the queue, or null for the defaults.</param>
        /// <param name="throttle">When a caller is throttled after too many refusals, or null for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public AuditService(DatabaseDriverBase database, LoggingModule? logging = null, AuditQueueOptions? options = null, CallerThrottleOptions? throttle = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Logging = logging;
            _Queue = new AuditQueue(options ?? new AuditQueueOptions(), StoreAsync);
            _Throttle = new CallerThrottle(throttle ?? new CallerThrottleOptions(), _Queue.Post);
        }

        /// <summary>
        /// Whether any caller is throttled now (<see cref="Throttled"/>).
        /// </summary>
        public bool IsThrottling
        {
            get
            {
                return _Throttle.IsThrottling;
            }
        }

        /// <summary>
        /// The throttle of callers with too many refusals.
        /// </summary>
        internal CallerThrottle Throttle
        {
            get
            {
                return _Throttle;
            }
        }

        /// <summary>
        /// Check a request against the throttle of its caller (<see cref="CallerThrottleOptions"/>): a caller with more
        /// refusals than it may have in a short time is throttled, and its requests are refused without being evaluated.
        /// A throttled request is counted in the caller's throttle record, never recorded by itself. Call it after authentication, which tells the caller.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <param name="requestType">Request type for the throttle record, or null for the context's.</param>
        /// <returns>Seconds until the throttle ends (for <c>Retry-After</c>), or null when the caller is not throttled.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public int? Throttled(RequestContext context, string? requestType = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (!_Throttle.IsThrottling) return null;
            AuditRecord request = AuditRecordFactory.FromContext(AuditEventTypeEnum.RateLimited, context);
            if (!String.IsNullOrEmpty(requestType)) request.RequestType = requestType;
            TimeSpan? retry = _Throttle.Check(request);
            if (retry == null) return null;
            return Math.Max(1, (int)Math.Ceiling(retry.Value.TotalSeconds));
        }

        /// <summary>
        /// The caller of a request, for <see cref="IsThrottled"/>. A connection can keep it as long as its principal stays.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <returns>Key.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static string ThrottleKey(RequestContext context)
        {
            return CallerThrottle.Key(AuditRecordFactory.FromContext(AuditEventTypeEnum.RateLimited, context));
        }

        /// <summary>
        /// Whether a caller is throttled now. Counts nothing, unlike <see cref="Throttled"/>.
        /// </summary>
        /// <param name="key">The caller, from <see cref="ThrottleKey"/>.</param>
        /// <returns>True when its next request would be refused.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        public bool IsThrottled(string key)
        {
            ArgumentNullException.ThrowIfNull(key);
            return _Throttle.IsThrottled(key);
        }

        /// <summary>
        /// Queue a record. Never waits.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <exception cref="ArgumentNullException"><paramref name="record"/> is null.</exception>
        public void Post(AuditRecord record)
        {
            Enqueue(record);
        }

        /// <summary>
        /// Queue a record of a request. Never waits.
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <param name="context">Request context.</param>
        /// <param name="description">Description, or null.</param>
        /// <param name="statusCode">Status code, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public void Post(AuditEventTypeEnum eventType, RequestContext context, string? description = null, int? statusCode = null)
        {
            Enqueue(Build(eventType, context, description, statusCode));
        }

        /// <summary>
        /// Queue an authorization denial and count it, as <see cref="RecordDenialAsync"/> does. Never waits.
        /// </summary>
        /// <param name="context">Request context, with its authorization result, resource type, and operation set.</param>
        /// <param name="reason">Free-text reason; never a secret.</param>
        /// <param name="statusCode">Status code returned.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public void PostDenial(RequestContext context, string? reason, int statusCode)
        {
            Enqueue(Denial(context, reason, statusCode));
        }

        /// <summary>
        /// Queue an authorization bypass. Never waits.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public void PostBypass(RequestContext context)
        {
            Enqueue(Bypass(context));
        }

        /// <summary>
        /// Wait, for a few seconds at most, while the principal of a request has more script changes and version deletes
        /// queued than it may. Returns at once for a request that is not authenticated.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. Completed unless the limit is reached.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public ValueTask WaitAsync(RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (!_Queue.IsCrowded || !context.IsAuthenticated) return ValueTask.CompletedTask;
            return _Queue.WaitAsync(AuditQueueSource.Of(AuditRecordFactory.FromContext(AuditEventTypeEnum.ScriptManaged, context)), token);
        }

        /// <summary>
        /// Store every record that is queued now. Gives up after 5 seconds; the records stay queued then.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the time ran out.</returns>
        public Task<bool> FlushAsync(CancellationToken token = default)
        {
            return FlushAsync(null, token);
        }

        /// <summary>
        /// Store every record that is queued now and the counts of the throttles that go on, when the process ends. Gives up
        /// after 5 seconds.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the time ran out.</returns>
        public Task<bool> FinishAsync(CancellationToken token = default)
        {
            _Throttle.Sweep(true);
            return FlushAsync(null, token);
        }

        private async Task<bool> FlushAsync(string? tenantId, CancellationToken token)
        {
            _Throttle.Sweep();
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(_FlushLimitMs);
                try
                {
                    await _Queue.FlushAsync(tenantId, limit.Token).ConfigureAwait(false);
                    return true;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    _Logging?.Warn(_Header + "records worth " + _Queue.Units + " units are still not stored after " + _FlushLimitMs + " ms");
                    return false;
                }
            }
        }

        /// <summary>
        /// Store a record.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when stored; false when the store failed (logged and counted).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="record"/> is null.</exception>
        public async Task<bool> RecordAsync(AuditRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            _Throttle.Refused(record);
            try
            {
                await _Database.AuditRecords.CreateAsync(record, token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                WardenTelemetry.RecordAuditWriteError();
                _Logging?.Warn(_Header + "could not store " + record.EventType + " record for request " + (record.RequestId ?? "(none)") + ": " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Store a record of a request event, built from the request context.
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <param name="context">Request context.</param>
        /// <param name="description">Short description, or null to keep the one built from the context (the version IDs of a permanent version delete, or none).</param>
        /// <param name="statusCode">Response status code, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when stored.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public Task<bool> RecordAsync(AuditEventTypeEnum eventType, RequestContext context, string? description = null, int? statusCode = null, CancellationToken token = default)
        {
            return RecordAsync(Build(eventType, context, description, statusCode), token);
        }

        /// <summary>
        /// Store an authorization denial and count it on <c>authz_denials_total</c> (one record and one increment per
        /// denial, the W6 acceptance criterion). The metric's <c>reason</c> label is the authorization result
        /// (<c>denied_explicit</c>, <c>denied_implicit</c>, <c>notfound</c>, <c>conflict</c>); the free-text reason goes
        /// only into the record.
        /// </summary>
        /// <param name="context">Request context, with its authorization result, resource type, and operation set.</param>
        /// <param name="reason">Free-text reason (for example <c>credential scope missing Write</c>); never a secret.</param>
        /// <param name="statusCode">Status code returned (403, or 404 for another tenant's resource).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when stored.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public Task<bool> RecordDenialAsync(RequestContext context, string? reason, int statusCode, CancellationToken token = default)
        {
            return RecordAsync(Denial(context, reason, statusCode), token);
        }

        /// <summary>
        /// Store an authorization bypass on a control-plane route (<see cref="AuthorizationContext.Bypass"/> must be set).
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when stored.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public Task<bool> RecordBypassAsync(RequestContext context, CancellationToken token = default)
        {
            return RecordAsync(Bypass(context), token);
        }

        /// <summary>
        /// Store an event that has no request.
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <param name="tenantId">Tenant, or null for a platform event.</param>
        /// <param name="description">Short description, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when stored.</returns>
        public Task<bool> RecordSystemAsync(AuditEventTypeEnum eventType, string? tenantId, string? description, CancellationToken token = default)
        {
            return RecordAsync(AuditRecordFactory.System(eventType, tenantId, description), token);
        }

        /// <summary>
        /// Read a record within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it is not in that tenant.</returns>
        public Task<AuditRecord?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            return _Database.AuditRecords.ReadAsync(tenantId, id, token);
        }

        /// <summary>
        /// Search a tenant's records.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter, or null.</param>
        /// <param name="query">Paging, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        public async Task<EnumerationResult<AuditRecord>> EnumerateAsync(string tenantId, AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            await FlushAsync(tenantId, token).ConfigureAwait(false);
            return await _Database.AuditRecords.EnumerateAsync(tenantId, filter, query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Delete a record within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed in that tenant.</returns>
        public Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            return _Database.AuditRecords.DeleteAsync(tenantId, id, token);
        }

        /// <summary>
        /// Delete a tenant's records that match a filter.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter, or null for all of the tenant's records.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records deleted.</returns>
        public async Task<long> DeleteManyAsync(string tenantId, AuditFilter? filter, CancellationToken token = default)
        {
            await FlushAsync(tenantId, token).ConfigureAwait(false);
            return await _Database.AuditRecords.DeleteManyAsync(tenantId, filter, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a record in any tenant (a system method).
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        public Task<AuditRecord?> ReadSystemAsync(string id, CancellationToken token = default)
        {
            return _Database.AuditRecords.ReadAsync(id, token);
        }

        /// <summary>
        /// Search records in every tenant, or in <see cref="AuditFilter.TenantId"/> (a system method).
        /// </summary>
        /// <param name="filter">Filter, or null.</param>
        /// <param name="query">Paging, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        public async Task<EnumerationResult<AuditRecord>> EnumerateSystemAsync(AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            await FlushAsync(filter?.TenantId, token).ConfigureAwait(false);
            return await _Database.AuditRecords.EnumerateAsync(filter, query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Delete a record in any tenant (a system method).
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        public Task<bool> DeleteSystemAsync(string id, CancellationToken token = default)
        {
            return _Database.AuditRecords.DeleteAsync(id, token);
        }

        /// <summary>
        /// Delete records that match a filter in every tenant, or in <see cref="AuditFilter.TenantId"/> (a system method).
        /// </summary>
        /// <param name="filter">Filter, or null for every record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records deleted.</returns>
        public async Task<long> DeleteManySystemAsync(AuditFilter? filter, CancellationToken token = default)
        {
            await FlushAsync(filter?.TenantId, token).ConfigureAwait(false);
            return await _Database.AuditRecords.DeleteManyAsync(filter, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Delete records created before a cutoff in every tenant (a system method, for retention).
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records deleted.</returns>
        public Task<long> PruneAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            return _Database.AuditRecords.PruneAsync(olderThanUtc, token);
        }

        private void Enqueue(AuditRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            _Throttle.Refused(record);
            _Queue.Post(record);
        }

        private static AuditRecord Build(AuditEventTypeEnum eventType, RequestContext context, string? description, int? statusCode)
        {
            AuditRecord record = AuditRecordFactory.FromContext(eventType, context);
            if (description != null) record.StatusDescription = description;
            record.StatusCode = statusCode;
            return record;
        }

        private static AuditRecord Denial(RequestContext context, string? reason, int statusCode)
        {
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthorizationDenied, context);
            record.DenialReason = reason;
            record.StatusCode = statusCode;
            WardenTelemetry.RecordDenial(
                context.Authorization.Result == AuthorizationResultEnum.None ? "denied" : WardenTelemetry.Label(context.Authorization.Result),
                context.Authorization.OperationType?.ToString(),
                context.Authorization.ResourceType?.ToString());
            return record;
        }

        private static AuditRecord Bypass(RequestContext context)
        {
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthorizationBypass, context);
            if (String.IsNullOrEmpty(record.BypassReason)) record.BypassReason = "unspecified";
            return record;
        }

        private async Task<IReadOnlyList<AuditRecord>> StoreAsync(IReadOnlyList<AuditRecord> records)
        {
            string problem;
            try
            {
                await _Database.AuditRecords.CreateManyAsync(records, CancellationToken.None).ConfigureAwait(false);
                return Array.Empty<AuditRecord>();
            }
            catch (Exception ex)
            {
                problem = ex.GetType().Name + ": " + ex.Message;
            }

            // One record may be the problem, so each is tried alone.
            for (int i = 0; i < records.Count; i++)
            {
                if (await StoreAloneAsync(records[i]).ConfigureAwait(false)) continue;
                _Logging?.Warn(_Header + "the audit store takes no records, trying again: " + problem);
                List<AuditRecord> rest = new List<AuditRecord>();
                for (int j = i; j < records.Count; j++) rest.Add(records[j]);
                return rest;
            }

            return Array.Empty<AuditRecord>();
        }

        /// <summary>
        /// Store one record. Its details are given up only when they are the problem: when the database takes a plain record
        /// in its place, with the same ID, type, tenant, and time. False when it takes neither, so that it is tried again.
        /// </summary>
        private async Task<bool> StoreAloneAsync(AuditRecord record)
        {
            string problem;
            try
            {
                await _Database.AuditRecords.CreateManyAsync(new AuditRecord[] { record }, CancellationToken.None).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                problem = ex.GetType().Name + ": " + ex.Message;
            }

            try
            {
                // It is there when only the answer to an earlier try was lost.
                if (await _Database.AuditRecords.ReadAsync(record.Id, CancellationToken.None).ConfigureAwait(false) != null) return true;
                AuditRecord plain = AuditRecordFactory.System(record.EventType, record.TenantId, "the database refused the details of this event");
                plain.Id = record.Id;
                plain.CreatedUtc = record.CreatedUtc;
                plain.LastUpdateUtc = record.CreatedUtc;
                await _Database.AuditRecords.CreateManyAsync(new AuditRecord[] { plain }, CancellationToken.None).ConfigureAwait(false);
                if (await ReplaceAsync(plain, record).ConfigureAwait(false)) return true;
                WardenTelemetry.RecordAuditWriteError();
                _Logging?.Warn(_Header + "stored audit record " + record.Id + " without its details: " + problem);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// The database may have begun to take records only just before the plain one, so the record itself is tried once more.
        /// </summary>
        private async Task<bool> ReplaceAsync(AuditRecord plain, AuditRecord record)
        {
            record.Id = new AuditRecord().Id;
            try
            {
                await _Database.AuditRecords.CreateManyAsync(new AuditRecord[] { record }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return false;
            }

            await _Database.AuditRecords.DeleteAsync(plain.Id, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
    }
}
