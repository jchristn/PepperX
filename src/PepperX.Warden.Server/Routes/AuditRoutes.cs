namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Audit records (W6.2, W15.2): <c>/v1.0/tenants/{tenantGuid}/audit</c> for a tenant's administrators, and
    /// <c>/v1.0/audit</c> across every tenant (system events included) for system administrators. Lists take the
    /// <see cref="AuditFilter"/> fields as query parameters or, on <c>enumerate</c>, in an <see cref="AuditQuery"/> body.
    /// Deletes and prunes are themselves audited (<see cref="AuditEventTypeEnum.AuditPurged"/>). Thread-safe.
    /// </summary>
    public sealed class AuditRoutes
    {
        private const string _Tag = "Audit";
        private readonly ManagementApi _Api;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public AuditRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            foreach (bool system in new bool[] { false, true })
            {
                bool s = system;
                string basePath = s ? "/v1.0/audit" : "/v1.0/tenants/{tenantGuid}/audit";
                string who = s ? "System administrators only, every tenant and system events. " : "The tenant's records. ";
                Func<OpenApiRouteMetadata, OpenApiRouteMetadata> scope = o => s ? o : ManagementOpenApi.Tenant(o);
                _Api.Get(server, basePath, r => _Api.HandleAsync(r, c => ListAsync(r, s, FromQuery(r))), o => Filters(ManagementOpenApi.List(scope(o), _Tag, who + "List audit records, newest first by default.", nameof(AuditRecord))));
                _Api.Post(server, basePath + "/enumerate", r => _Api.HandleAsync(r, c => ListAsync(r, s, ManagementApi.ReadBody<AuditQuery>(r))), o => ManagementOpenApi.Enumerate(scope(o), _Tag, who + "Same as the GET list with an AuditQuery body.", nameof(AuditRecord), nameof(AuditQuery)));
                _Api.Post(server, basePath + "/delete", r => _Api.HandleAsync(r, c => DeleteManyAsync(c, r, s)), o => ManagementOpenApi.Write(scope(o), _Tag, who + "Delete every record that matches the AuditQuery filter in the body. Returns deletedCount.", nameof(AuditQuery), nameof(DeleteCountResponse), 200));
                _Api.Post(server, basePath + "/prune", r => _Api.HandleAsync(r, c => PruneAsync(c, r, s)), o => ManagementOpenApi.Write(scope(o), _Tag, who + "Delete records created before olderThanUtc. Returns deletedCount.", nameof(AuditPruneRequest), nameof(DeleteCountResponse), 200));
                _Api.Get(server, basePath + "/{auditGuid}", r => _Api.HandleAsync(r, c => ReadAsync(r, s)), o => ManagementOpenApi.Read(scope(o), _Tag, who + "Read one record.", "auditGuid", nameof(AuditRecord)));
                _Api.Delete(server, basePath + "/{auditGuid}", r => _Api.HandleAsync(r, c => DeleteAsync(c, r, s)), o => ManagementOpenApi.NoContent(ManagementOpenApi.Path(scope(o), "auditGuid"), _Tag, who + "Delete one record."));
            }
        }

        private static OpenApiRouteMetadata Filters(OpenApiRouteMetadata openApi)
        {
            return openApi
                .WithParameter(OpenApiParameterMetadata.Query("tenantId", "Tenant (system route only)", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("eventType", "Event type; comma-separated for several", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("principalId", "Principal ID", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("userId", "User ID", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("credentialId", "Credential ID", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("resourceId", "Resource ID", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("requestId", "Request ID", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("correlationId", "Correlation ID", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("sessionId", "Session ID", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("protocol", "Management, Rest, S3, WebSocket, McpHttp, McpTcp, or Resp", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("requestType", "Request type, the logical operation an authorization decision named (ObjectWrite, ContainerAclRead, ObjectVersionDelete), matched exactly", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("statusCode", "HTTP status code", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("fromUtc", "Range start, inclusive (ISO 8601)", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("toUtc", "Range end, exclusive (ISO 8601)", false, null));
        }

        private static AuditQuery FromQuery(ApiRequest request)
        {
            EnumerationQuery q = QueryParameters.Enumeration(request);
            AuditQuery query = new AuditQuery();
            query.MaxResults = q.MaxResults;
            query.Skip = q.Skip;
            query.ContinuationToken = q.ContinuationToken;
            query.Ordering = q.Ordering;
            query.CreatedAfterUtc = q.CreatedAfterUtc;
            query.CreatedBeforeUtc = q.CreatedBeforeUtc;
            query.Search = q.Search;
            query.TenantId = QueryParameters.Text(request, "tenantId");
            string? types = QueryParameters.Text(request, "eventType");
            if (!String.IsNullOrEmpty(types))
            {
                query.EventTypes = new List<AuditEventTypeEnum>();
                foreach (string part in types.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    AuditEventTypeEnum value;
                    if (!Enum.TryParse(part, true, out value)) throw new ArgumentException("Unknown event type " + part + ".");
                    query.EventTypes.Add(value);
                }
            }

            query.PrincipalId = QueryParameters.Text(request, "principalId");
            query.UserId = QueryParameters.Text(request, "userId");
            query.CredentialId = QueryParameters.Text(request, "credentialId");
            query.SessionId = QueryParameters.Text(request, "sessionId");
            query.ResourceId = QueryParameters.Text(request, "resourceId");
            query.RequestId = QueryParameters.Text(request, "requestId");
            query.CorrelationId = QueryParameters.Text(request, "correlationId");
            query.Protocol = QueryParameters.EnumValue<ProtocolEnum>(request, "protocol");
            query.RequestType = QueryParameters.Text(request, "requestType");
            query.StatusCode = QueryParameters.Integer(request, "statusCode");
            query.FromUtc = QueryParameters.Timestamp(request, "fromUtc");
            query.ToUtc = QueryParameters.Timestamp(request, "toUtc");
            return query;
        }

        private async Task<object> ListAsync(ApiRequest request, bool system, AuditQuery query)
        {
            AuditService audit = Audit();
            AuditFilter filter = query.ToFilter();
            if (system) return await audit.EnumerateSystemAsync(filter, query.ToEnumerationQuery(), request.CancellationToken).ConfigureAwait(false);
            filter.TenantId = null;
            return await audit.EnumerateAsync(ManagementApi.Tenant(request), filter, query.ToEnumerationQuery(), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> ReadAsync(ApiRequest request, bool system)
        {
            AuditService audit = Audit();
            string id = ManagementApi.Parameter(request, "auditGuid");
            AuditRecord? record = system
                ? await audit.ReadSystemAsync(id, request.CancellationToken).ConfigureAwait(false)
                : await audit.ReadAsync(ManagementApi.Tenant(request), id, request.CancellationToken).ConfigureAwait(false);
            if (record == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Audit record not found.");
            return record;
        }

        private async Task<object> DeleteAsync(RequestContext context, ApiRequest request, bool system)
        {
            AuditService audit = Audit();
            string id = ManagementApi.Parameter(request, "auditGuid");
            string? tenantId = system ? null : ManagementApi.Tenant(request);
            bool deleted = system
                ? await audit.DeleteSystemAsync(id, request.CancellationToken).ConfigureAwait(false)
                : await audit.DeleteAsync(tenantId!, id, request.CancellationToken).ConfigureAwait(false);
            if (!deleted) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Audit record not found.");
            await _Api.AuditAsync(AuditEventTypeEnum.AuditPurged, context, tenantId, ResourceTypeEnum.Audit, id, "audit record deleted", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> DeleteManyAsync(RequestContext context, ApiRequest request, bool system)
        {
            AuditService audit = Audit();
            AuditQuery query = ManagementApi.ReadBody<AuditQuery>(request);
            AuditFilter filter = query.ToFilter();
            string? tenantId = system ? null : ManagementApi.Tenant(request);
            if (!system) filter.TenantId = null;
            long deleted = system
                ? await audit.DeleteManySystemAsync(filter, request.CancellationToken).ConfigureAwait(false)
                : await audit.DeleteManyAsync(tenantId!, filter, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.AuditPurged, context, tenantId, ResourceTypeEnum.Audit, null, deleted + " audit record(s) deleted by filter", 200, request.CancellationToken).ConfigureAwait(false);
            return new DeleteCountResponse(deleted);
        }

        private async Task<object> PruneAsync(RequestContext context, ApiRequest request, bool system)
        {
            AuditService audit = Audit();
            AuditPruneRequest body = ManagementApi.ReadBody<AuditPruneRequest>(request);
            if (body.OlderThanUtc == null) throw new ArgumentException("olderThanUtc is required.");
            DateTime cutoff = body.OlderThanUtc.Value.ToUniversalTime();
            string? tenantId = system ? null : ManagementApi.Tenant(request);
            long deleted;
            if (system)
            {
                deleted = await audit.PruneAsync(cutoff, request.CancellationToken).ConfigureAwait(false);
            }
            else
            {
                AuditFilter filter = new AuditFilter();
                filter.ToUtc = cutoff;
                deleted = await audit.DeleteManyAsync(tenantId!, filter, request.CancellationToken).ConfigureAwait(false);
            }

            await _Api.AuditAsync(AuditEventTypeEnum.AuditPurged, context, tenantId, ResourceTypeEnum.Audit, null, deleted + " audit record(s) older than " + cutoff.ToString("o") + " pruned", 200, request.CancellationToken).ConfigureAwait(false);
            return new DeleteCountResponse(deleted);
        }

        private AuditService Audit()
        {
            return _Api.Audit ?? throw new ManagementException(503, "Unavailable", "The audit service is not running.");
        }
    }
}
