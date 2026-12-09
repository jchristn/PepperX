namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.Settings;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Request history routes on the management port (W6.3; <c>BACKEND_ARCHITECTURE.md</c>, API Surface), under
    /// <c>/v1.0/api/request-history</c>. Every route needs an authenticated <see cref="RequestContext"/> (401 otherwise).
    /// A tenant principal sees only its own tenant, and naming another tenant is refused (403). A system administrator
    /// sees every tenant, or one tenant with <c>tenantId</c>. Deletes need a system administrator or a tenant
    /// administrator until W5's operation scope map takes over. When recording is disabled the routes still answer:
    /// lists are empty pages and summaries are zero-filled. Thread-safe.
    /// </summary>
    public sealed class RequestHistoryRoutes
    {
        /// <summary>
        /// Route prefix.
        /// </summary>
        public const string BasePath = "/v1.0/api/request-history";

        private const string _Tag = "Request History";
        private readonly DatabaseDriverBase _Database;
        private readonly WardenRequestHistorySettings _Settings;
        private readonly Func<HttpContextBase, RequestContext?> _Context;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="settings">Request history settings.</param>
        /// <param name="context">Returns the request's context (normally <c>ctx.Metadata</c> as set by authentication), or null
        /// when the request is not authenticated.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public RequestHistoryRoutes(DatabaseDriverBase database, WardenRequestHistorySettings settings, Func<HttpContextBase, RequestContext?> context)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Context = context ?? throw new ArgumentNullException(nameof(context));
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            ArgumentNullException.ThrowIfNull(server);

            server.Get(BasePath, ListAsync, openApi => Filters(openApi
                .WithTag(_Tag)
                .WithDescription("List captured requests, newest first by default, as an EnumerationResult. Bodies and headers are omitted."))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Page size, 1 to 1000 (default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithParameter(OpenApiParameterMetadata.Query("ordering", "CreatedDescending (default) or CreatedAscending", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("One page of entries", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Bad parameter"))
                .WithResponse(401, OpenApiResponseMetadata.Unauthorized())
                .WithResponse(403, OpenApiResponseMetadata.Forbidden()));

            server.Post<RequestHistoryQuery>(BasePath + "/enumerate", EnumerateAsync, openApi => openApi
                .WithTag(_Tag)
                .WithDescription("Same as the GET list, with the EnumerationQuery and the filter fields in the JSON body.")
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "RequestHistoryQuery", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("One page of entries", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Bad parameter"))
                .WithResponse(401, OpenApiResponseMetadata.Unauthorized())
                .WithResponse(403, OpenApiResponseMetadata.Forbidden()));

            server.Get(BasePath + "/summary", SummaryAsync, openApi => Filters(openApi
                .WithTag(_Tag)
                .WithDescription("Time-bucketed counts for charts. Every bucket in the range is returned; a range that needs more than 1000 buckets is refused with 400."))
                .WithParameter(OpenApiParameterMetadata.Query("bucketMinutes", "Bucket width in minutes (required)", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Summary", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Missing range or too many buckets"))
                .WithResponse(401, OpenApiResponseMetadata.Unauthorized())
                .WithResponse(403, OpenApiResponseMetadata.Forbidden()));

            server.Get(BasePath + "/{id}", ReadAsync, openApi => openApi
                .WithTag(_Tag)
                .WithDescription("Read one entry, with redacted headers and any captured bodies.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Entry ID", null))
                .WithResponse(200, OpenApiResponseMetadata.Json("Entry", null))
                .WithResponse(401, OpenApiResponseMetadata.Unauthorized())
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Delete(BasePath + "/{id}", DeleteAsync, openApi => openApi
                .WithTag(_Tag)
                .WithDescription("Delete one entry. Needs a system or tenant administrator.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Entry ID", null))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(401, OpenApiResponseMetadata.Unauthorized())
                .WithResponse(403, OpenApiResponseMetadata.Forbidden())
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Delete(BasePath, DeleteManyAsync, openApi => Filters(openApi
                .WithTag(_Tag)
                .WithDescription("Delete every entry that matches the filter. Needs a system or tenant administrator. Returns deletedCount."))
                .WithResponse(200, OpenApiResponseMetadata.Json("Deleted count", null))
                .WithResponse(401, OpenApiResponseMetadata.Unauthorized())
                .WithResponse(403, OpenApiResponseMetadata.Forbidden()));
        }

        private static OpenApiRouteMetadata Filters(OpenApiRouteMetadata openApi)
        {
            return openApi
                .WithParameter(OpenApiParameterMetadata.Query("tenantId", "Tenant (system administrators only)", false))
                .WithParameter(OpenApiParameterMetadata.Query("userId", "User ID", false))
                .WithParameter(OpenApiParameterMetadata.Query("method", "HTTP method", false))
                .WithParameter(OpenApiParameterMetadata.Query("statusCode", "Status code", false))
                .WithParameter(OpenApiParameterMetadata.Query("pathContains", "Case-insensitive path substring", false))
                .WithParameter(OpenApiParameterMetadata.Query("protocol", "Management, Rest, S3, WebSocket, McpHttp, McpTcp, or Resp", false))
                .WithParameter(OpenApiParameterMetadata.Query("fromUtc", "Range start, inclusive (ISO 8601)", false))
                .WithParameter(OpenApiParameterMetadata.Query("toUtc", "Range end, exclusive (ISO 8601)", false));
        }

        private Task<object> ListAsync(ApiRequest request)
        {
            return HandleAsync(request, false, async (context, scope) =>
            {
                RequestHistoryFilter filter = Filter(request);
                EnumerationQuery query = QueryParameters.Enumeration(request);
                return await EnumerateAsync(request, scope, filter, query).ConfigureAwait(false);
            });
        }

        private Task<object> EnumerateAsync(ApiRequest request)
        {
            return HandleAsync(request, false, async (context, scope) =>
            {
                RequestHistoryQuery body = request.GetData<RequestHistoryQuery>() ?? new RequestHistoryQuery();
                RequestHistoryFilter filter = body.ToFilter();
                return await EnumerateAsync(request, scope, filter, body.ToEnumerationQuery()).ConfigureAwait(false);
            });
        }

        private async Task<object> EnumerateAsync(ApiRequest request, RequestHistoryScope scope, RequestHistoryFilter filter, EnumerationQuery query)
        {
            if (!ApplyScope(request, scope, filter, out object? refusal)) return refusal!;
            if (!_Settings.Enabled) return EnumerationResult<RequestHistoryEntry>.Build(query, 0, 0, new List<RequestHistoryEntry>(), null);
            if (scope.System) return await _Database.RequestHistory.EnumerateAsync(filter, query, request.CancellationToken).ConfigureAwait(false);
            return await _Database.RequestHistory.EnumerateAsync(scope.TenantId!, filter, query, request.CancellationToken).ConfigureAwait(false);
        }

        private Task<object> SummaryAsync(ApiRequest request)
        {
            return HandleAsync(request, false, async (context, scope) =>
            {
                RequestHistoryFilter filter = Filter(request);
                int? bucketMinutes = QueryParameters.Integer(request, "bucketMinutes");
                if (bucketMinutes == null) throw new ArgumentException("bucketMinutes is required.");
                filter.BucketMinutes = bucketMinutes.Value;
                if (!ApplyScope(request, scope, filter, out object? refusal)) return refusal!;
                int buckets = RequestHistorySummaryBuilder.Validate(filter);
                if (!_Settings.Enabled) return RequestHistorySummaryBuilder.Build(filter, buckets, new DataTable());
                if (scope.System) return await _Database.RequestHistory.SummarizeAsync(filter, request.CancellationToken).ConfigureAwait(false);
                return await _Database.RequestHistory.SummarizeAsync(scope.TenantId!, filter, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ReadAsync(ApiRequest request)
        {
            return HandleAsync(request, false, async (context, scope) =>
            {
                string id = request.Parameters["id"] ?? String.Empty;
                RequestHistoryEntry? entry = scope.System
                    ? await _Database.RequestHistory.ReadAsync(id, request.CancellationToken).ConfigureAwait(false)
                    : await _Database.RequestHistory.ReadAsync(scope.TenantId!, id, request.CancellationToken).ConfigureAwait(false);
                if (entry == null) return Error(request, context, 404, "NotFound", "No request history entry " + id + ".");
                return entry;
            });
        }

        private Task<object> DeleteAsync(ApiRequest request)
        {
            return HandleAsync(request, true, async (context, scope) =>
            {
                string id = request.Parameters["id"] ?? String.Empty;
                bool deleted = scope.System
                    ? await _Database.RequestHistory.DeleteAsync(id, request.CancellationToken).ConfigureAwait(false)
                    : await _Database.RequestHistory.DeleteAsync(scope.TenantId!, id, request.CancellationToken).ConfigureAwait(false);
                if (!deleted) return Error(request, context, 404, "NotFound", "No request history entry " + id + ".");
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> DeleteManyAsync(ApiRequest request)
        {
            return HandleAsync(request, true, async (context, scope) =>
            {
                RequestHistoryFilter filter = Filter(request);
                if (!ApplyScope(request, scope, filter, out object? refusal)) return refusal!;
                long deleted = scope.System
                    ? await _Database.RequestHistory.DeleteManyAsync(filter, request.CancellationToken).ConfigureAwait(false)
                    : await _Database.RequestHistory.DeleteManyAsync(scope.TenantId!, filter, request.CancellationToken).ConfigureAwait(false);
                return new DeleteCountResponse(deleted);
            });
        }

        private async Task<object> HandleAsync(ApiRequest request, bool administrative, Func<RequestContext, RequestHistoryScope, Task<object>> body)
        {
            RequestContext? context = null;
            try
            {
                context = _Context(request.Http);
                if (context == null || !context.IsAuthenticated) return Error(request, context, 401, "Unauthorized", "Authentication is required.");
                RequestHistoryScope scope = new RequestHistoryScope();
                scope.System = context.IsAdmin;
                scope.TenantId = context.TenantId;
                if (!scope.System && String.IsNullOrEmpty(scope.TenantId)) return Error(request, context, 403, "Forbidden", "The caller has no tenant.");
                if (administrative && !context.IsAdmin && !context.IsTenantAdmin) return Error(request, context, 403, "Forbidden", "Deleting request history needs a system or tenant administrator.");
                return await body(context, scope).ConfigureAwait(false);
            }
            catch (EnumerationQueryException ex)
            {
                return Error(request, context, 400, "BadRequest", ex.Message);
            }
            catch (ArgumentException ex)
            {
                return Error(request, context, 400, "BadRequest", ex.Message);
            }
            catch (OperationCanceledException)
            {
                return Error(request, context, 499, "Cancelled", "The request was cancelled.");
            }
        }

        private static bool ApplyScope(ApiRequest request, RequestHistoryScope scope, RequestHistoryFilter filter, out object? refusal)
        {
            refusal = null;
            if (scope.System) return true;
            if (!String.IsNullOrEmpty(filter.TenantId) && !String.Equals(filter.TenantId, scope.TenantId, StringComparison.Ordinal))
            {
                refusal = Error(request, null, 403, "Forbidden", "Only system administrators may name another tenant.");
                return false;
            }

            filter.TenantId = null;
            return true;
        }

        private static RequestHistoryFilter Filter(ApiRequest request)
        {
            RequestHistoryFilter filter = new RequestHistoryFilter();
            filter.TenantId = QueryParameters.Text(request, "tenantId");
            filter.UserId = QueryParameters.Text(request, "userId");
            filter.Method = QueryParameters.Text(request, "method");
            filter.StatusCode = QueryParameters.Integer(request, "statusCode");
            filter.PathContains = QueryParameters.Text(request, "pathContains");
            filter.Protocol = QueryParameters.EnumValue<ProtocolEnum>(request, "protocol");
            filter.FromUtc = QueryParameters.Timestamp(request, "fromUtc");
            filter.ToUtc = QueryParameters.Timestamp(request, "toUtc");
            return filter;
        }

        private static ErrorResponse Error(ApiRequest request, RequestContext? context, int status, string code, string message)
        {
            request.Http.Response.StatusCode = status;
            ErrorResponse error = new ErrorResponse(code, message, context?.RequestId);
            error.TraceId = context?.TraceId;
            return error;
        }
    }
}
