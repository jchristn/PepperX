namespace PepperX.Warden.Core.Services
{
    using System;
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
    /// The audit store's service handle (W6.1, W6.2; <c>AUTHENTICATION.md</c>, Audit Store API). Recording methods write
    /// synchronously at the point of decision (never through the request history queue, so they are not dropped) and
    /// never throw for a store failure: they log it, count it on <c>warden_audit_write_errors_total</c>, and return
    /// false, so an audit outage cannot turn a denial into an error. Read and delete methods come in tenant-scoped
    /// form, which never sees another tenant's records nor null-tenant records, and in explicit system form for system
    /// administrators. Thread-safe.
    /// </summary>
    public class AuditService
    {
        private const string _Header = "[AuditService] ";
        private readonly DatabaseDriverBase _Database;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public AuditService(DatabaseDriverBase database, LoggingModule? logging = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Logging = logging;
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
            AuditRecord record = AuditRecordFactory.FromContext(eventType, context);
            if (description != null) record.StatusDescription = description;
            record.StatusCode = statusCode;
            return RecordAsync(record, token);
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
            ArgumentNullException.ThrowIfNull(context);
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthorizationDenied, context);
            record.DenialReason = reason;
            record.StatusCode = statusCode;
            WardenTelemetry.RecordDenial(
                context.Authorization.Result == AuthorizationResultEnum.None ? "denied" : WardenTelemetry.Label(context.Authorization.Result),
                context.Authorization.OperationType?.ToString(),
                context.Authorization.ResourceType?.ToString());
            return RecordAsync(record, token);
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
            ArgumentNullException.ThrowIfNull(context);
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthorizationBypass, context);
            if (String.IsNullOrEmpty(record.BypassReason)) record.BypassReason = "unspecified";
            return RecordAsync(record, token);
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
        public Task<EnumerationResult<AuditRecord>> EnumerateAsync(string tenantId, AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            return _Database.AuditRecords.EnumerateAsync(tenantId, filter, query, token);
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
        public Task<long> DeleteManyAsync(string tenantId, AuditFilter? filter, CancellationToken token = default)
        {
            return _Database.AuditRecords.DeleteManyAsync(tenantId, filter, token);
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
        public Task<EnumerationResult<AuditRecord>> EnumerateSystemAsync(AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            return _Database.AuditRecords.EnumerateAsync(filter, query, token);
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
        public Task<long> DeleteManySystemAsync(AuditFilter? filter, CancellationToken token = default)
        {
            return _Database.AuditRecords.DeleteManyAsync(filter, token);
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
    }
}
