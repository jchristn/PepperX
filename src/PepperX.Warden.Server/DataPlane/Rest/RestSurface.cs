namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Serialization;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using SyslogLogging;

    /// <summary>
    /// What the REST data plane's parts share (W8): the services, the settings, and the helpers that authorize, answer,
    /// and forward a request. Thread-safe; immutable after construction.
    /// </summary>
    public sealed class RestSurface
    {
        /// <summary>
        /// Headers that carry Warden credentials or tenant hints. They are removed before a request reaches a node.
        /// </summary>
        public static IReadOnlyList<string> CredentialHeaders { get; } = new List<string>
        {
            "Authorization", "x-token", "x-access-key", "x-secret-key", "x-signature", "x-date", "x-nonce",
            "x-content-sha256", "x-tenant-guid", "x-email", "x-password", "x-api-key"
        };

        /// <summary>
        /// Authentication service.
        /// </summary>
        public AuthenticationService Authentication { get; }

        /// <summary>
        /// Authorization evaluator.
        /// </summary>
        public AuthorizationEvaluator Authorization { get; }

        /// <summary>
        /// Container namespace.
        /// </summary>
        public ContainerNamespaceService Namespace { get; }

        /// <summary>
        /// Container create and delete flows.
        /// </summary>
        public ContainerProvisioningService Provisioning { get; }

        /// <summary>
        /// Per-tenant RESP indexes.
        /// </summary>
        public RespIndexService RespIndexes { get; }

        /// <summary>
        /// Warden's own calls to the node.
        /// </summary>
        public RestNodeClient Node { get; }

        /// <summary>
        /// REST protocol limits.
        /// </summary>
        public RestProtocolSettings Options { get; }

        /// <summary>
        /// Whether system administrators must name a tenant (<c>x-tenant-guid</c>) for tenant-scoped routes. When false,
        /// an administrator without a tenant reaches the node's containers by their backend names, unrewritten.
        /// </summary>
        public bool RequireTenantHeaderForAdmins { get; }

        /// <summary>
        /// Response rewriter.
        /// </summary>
        public RestJsonRewriter Rewriter { get; }

        /// <summary>
        /// Logging, or null.
        /// </summary>
        public LoggingModule? Logging { get; }

        /// <summary>
        /// Audit service for the <c>ObjectVersionDeleted</c> records of permanent version deletes on the REST, WebSocket,
        /// and MCP surfaces, or null for none.
        /// </summary>
        public AuditService? Audit { get; set; } = null;

        /// <summary>
        /// Scripts in command and transaction bodies, or null to deny them.
        /// </summary>
        public RestScripts? Scripts { get; set; } = null;

        /// <summary>
        /// Snapshot and backup ownership (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>), or null when not kept.
        /// </summary>
        public OwnershipService? Ownership { get; set; } = null;

        /// <summary>
        /// The allowed CORS origins (the management port's <c>Management.CorsOrigins</c>), read on every answer Warden
        /// builds itself and on every preflight. Defaults to any origin (<c>*</c>). Never null.
        /// </summary>
        public Func<IReadOnlyCollection<string>?> CorsOrigins
        {
            get
            {
                return _CorsOrigins;
            }
            set
            {
                _CorsOrigins = value ?? throw new ArgumentNullException(nameof(value));
            }
        }

        private static readonly IReadOnlyCollection<string> _AnyOrigin = new List<string> { "*" };

        private readonly WardenSerializer _Serializer = new WardenSerializer();
        private Func<IReadOnlyCollection<string>?> _CorsOrigins = () => _AnyOrigin;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="authentication">Authentication service.</param>
        /// <param name="authorization">Authorization evaluator.</param>
        /// <param name="ns">Container namespace.</param>
        /// <param name="provisioning">Container create and delete flows.</param>
        /// <param name="respIndexes">RESP index service.</param>
        /// <param name="node">Node client.</param>
        /// <param name="options">REST protocol limits.</param>
        /// <param name="requireTenantHeaderForAdmins">See <see cref="RequireTenantHeaderForAdmins"/>.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public RestSurface(
            AuthenticationService authentication,
            AuthorizationEvaluator authorization,
            ContainerNamespaceService ns,
            ContainerProvisioningService provisioning,
            RespIndexService respIndexes,
            RestNodeClient node,
            RestProtocolSettings options,
            bool requireTenantHeaderForAdmins,
            LoggingModule? logging = null)
        {
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            Namespace = ns ?? throw new ArgumentNullException(nameof(ns));
            Provisioning = provisioning ?? throw new ArgumentNullException(nameof(provisioning));
            RespIndexes = respIndexes ?? throw new ArgumentNullException(nameof(respIndexes));
            Node = node ?? throw new ArgumentNullException(nameof(node));
            Options = options ?? throw new ArgumentNullException(nameof(options));
            RequireTenantHeaderForAdmins = requireTenantHeaderForAdmins;
            Rewriter = new RestJsonRewriter(ns.Options.BackendPrefix);
            Logging = logging;
        }

        /// <summary>
        /// Authorize, with the stage span and metrics. Denials are audited by the evaluator's sink.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="scope">Operation.</param>
        /// <param name="resourceId">Frontend container ID, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public Task<AuthorizationDecision> AuthorizeAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token)
        {
            return AuthorizeAsync(context, scope, resourceId, ProtocolEnum.Rest, token);
        }

        /// <summary>
        /// Authorize, with the stage span and metrics labeled for a surface. Denials are audited by the evaluator's
        /// sink.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="scope">Operation.</param>
        /// <param name="resourceId">Frontend container ID, or null.</param>
        /// <param name="protocol">The surface the request arrived on, for telemetry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<AuthorizationDecision> AuthorizeAsync(RequestContext context, OperationScope scope, string? resourceId, ProtocolEnum protocol, CancellationToken token)
        {
            Stopwatch watch = Stopwatch.StartNew();
            AuthorizationDecision decision;
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Authorize))
            {
                decision = await Authorization.AuthorizeAsync(context, scope, resourceId, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(protocol, RequestStageEnum.Authorize, watch.Elapsed.TotalSeconds);
            WardenTelemetry.RecordAuthorization(decision.Result, scope.RequestType);
            return decision;
        }

        /// <summary>
        /// Every active container of a tenant, by name.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The containers. Never null.</returns>
        public async Task<List<FrontendContainer>> TenantContainersAsync(string tenantId, CancellationToken token)
        {
            List<FrontendContainer> all = new List<FrontendContainer>();
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = 1000;
            query.Ordering = PepperX.Warden.Core.Enums.EnumerationOrderEnum.NameAscending;
            for (int page = 0; page < 1000; page++)
            {
                query.Skip = page * 1000;
                EnumerationResult<FrontendContainer> result = await Namespace.Database.Containers.EnumerateAsync(tenantId, query, token).ConfigureAwait(false);
                foreach (FrontendContainer container in result.Objects)
                {
                    if (container.State == ContainerStateEnum.Active) all.Add(container);
                }

                if (result.EndOfResults || result.Objects.Count == 0) break;
            }

            return all;
        }

        /// <summary>
        /// The containers, of those given, on which the caller holds an operation. A bypass (administrator, tenant
        /// administrator) holds every one.
        /// </summary>
        /// <param name="context">Request, authorized.</param>
        /// <param name="bypass">The bypass of an earlier decision on the same request, or null.</param>
        /// <param name="containers">Candidates.</param>
        /// <param name="resourceType">Resource type.</param>
        /// <param name="operation">Operation.</param>
        /// <param name="adminClass">Admin-class (no fallback grants).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The permitted containers, in input order. Never null.</returns>
        public async Task<List<FrontendContainer>> PermittedAsync(RequestContext context, string? bypass, List<FrontendContainer> containers, ResourceTypeEnum resourceType, OperationTypeEnum operation, bool adminClass, CancellationToken token)
        {
            if (bypass != null || containers.Count == 0) return containers;
            EffectivePermissionSet? set = await PermissionsAsync(context, token).ConfigureAwait(false);
            if (set == null) return new List<FrontendContainer>();
            List<string> ids = new List<string>();
            foreach (FrontendContainer container in containers) ids.Add(container.Id);
            HashSet<string> permitted = new HashSet<string>(PermissionEvaluator.Filter(set, resourceType, operation, ids, adminClass), StringComparer.Ordinal);
            List<FrontendContainer> result = new List<FrontendContainer>();
            foreach (FrontendContainer container in containers)
            {
                if (permitted.Contains(container.Id)) result.Add(container);
            }

            return result;
        }

        /// <summary>
        /// The caller's effective permissions in its tenant (W5), from the resolver's cache.
        /// </summary>
        /// <param name="context">Request, authenticated, with its tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The set, or null when the request has no principal or no tenant.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<EffectivePermissionSet?> PermissionsAsync(RequestContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            PepperX.Warden.Core.Security.AuthenticationContext auth = context.Authentication;
            if (auth.PrincipalType == null || String.IsNullOrEmpty(context.TenantId)) return null;
            string? principalId = auth.PrincipalType == PrincipalTypeEnum.Credential ? (auth.Credential?.Id ?? auth.PrincipalId) : (auth.User?.Id ?? auth.PrincipalId);
            if (String.IsNullOrEmpty(principalId)) return null;
            return await Authorization.Resolver.ResolveAsync(context.TenantId, auth.PrincipalType.Value, principalId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// A Warden error body, for a node's answer that is replaced.
        /// </summary>
        /// <param name="requestId">Request ID.</param>
        /// <param name="code">Stable error code.</param>
        /// <param name="message">Message.</param>
        /// <returns>JSON. Never null.</returns>
        public string ErrorJson(string requestId, string code, string message)
        {
            return _Serializer.SerializeJson(new ErrorResponse(code, message, requestId));
        }

        /// <summary>
        /// Answer with a Warden error body.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="status">Status code.</param>
        /// <param name="code">Stable error code.</param>
        /// <param name="message">Message.</param>
        /// <param name="retryAfterSeconds">Retry-After, or null.</param>
        /// <returns>The decision. Never null.</returns>
        public GatewayDecision Error(RestRequestState state, RequestContext context, int status, string code, string message, int? retryAfterSeconds = null)
        {
            if (status == 404) AuditNotFound(context, null, message);
            ErrorResponse error = new ErrorResponse(code, message, context.RequestId);
            error.TraceId = context.TraceId;
            NameValueCollection? headers = null;
            if (retryAfterSeconds != null)
            {
                headers = new NameValueCollection();
                headers.Add("Retry-After", retryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture));
            }

            return Answer(state, context, status, _Serializer.SerializeJson(error), headers);
        }

        /// <summary>
        /// Answer an authenticated request whose method and path PepperX does not serve (no row of
        /// <see cref="OperationScopeMap.RestRoutes"/>, Warden's verified copy of PepperX's route table) with
        /// <c>404 NotFound</c> (UT-13). Nothing is forwarded, and the attempt is audited as an <c>AuthorizationDenied</c>
        /// record with the <c>NotFound</c> result and request type <c>Unmapped</c>, as every refusal is.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="method">HTTP method as received.</param>
        /// <param name="path">Path as received.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public GatewayDecision UnknownRoute(RestRequestState state, RequestContext context, string method, string path)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(method);
            ArgumentNullException.ThrowIfNull(path);
            string shown = path.Length > 256 ? path.Substring(0, 256) + "..." : path;
            AuditNotFound(context, OperationScopeMap.Unmapped, "PepperX has no route " + method.ToUpperInvariant() + " " + shown);
            ErrorResponse error = new ErrorResponse("NotFound", "No route matches " + method + " " + shown + ".", context.RequestId);
            error.TraceId = context.TraceId;
            return Answer(state, context, 404, _Serializer.SerializeJson(error), null);
        }

        /// <summary>
        /// Answer an authorization failure (<c>AUTHENTICATION.md</c> Authorization Failure Response).
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The operation refused.</param>
        /// <param name="decision">The decision.</param>
        /// <returns>The decision. Never null.</returns>
        public GatewayDecision Denied(RestRequestState state, RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            ErrorResponse error = AuthorizationFailure.Build(context, scope, decision);
            NameValueCollection? headers = null;
            if (decision.RetryAfterSeconds != null)
            {
                headers = new NameValueCollection();
                headers.Add("Retry-After", decision.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture));
            }

            return Answer(state, context, AuthorizationFailure.StatusCode(context, decision), _Serializer.SerializeJson(error), headers);
        }

        /// <summary>
        /// Answer with a JSON body Warden built.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="status">Status code.</param>
        /// <param name="json">JSON body, or null or empty for none.</param>
        /// <param name="headers">Extra headers, or null.</param>
        /// <returns>The decision. Never null.</returns>
        public GatewayDecision Answer(RestRequestState state, RequestContext context, int status, string? json, NameValueCollection? headers)
        {
            Fill(state, context);
            WardenTelemetry.RecordRequest(ProtocolEnum.Rest, WardenTelemetry.OutcomeOf(status));
            byte[] body = String.IsNullOrEmpty(json) || status == 204 ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(json);
            NameValueCollection cors = headers ?? new NameValueCollection();
            if (CorsPolicy.Apply(cors, _CorsOrigins(), state.Origin)) headers = cors;

            GatewayDecision decision = GatewayDecision.Respond(status, PepperX.Warden.Core.Constants.JsonContentType, body, headers);
            decision.State = state;
            return decision;
        }

        /// <summary>
        /// Audit a permanent version delete the node answered (V13.4): an <c>ObjectVersionDeleted</c> record naming the
        /// version IDs, stored in the background, when the request was one
        /// (<see cref="RestRequestState.VersionDeleteContext"/>) and the status is 2xx (or null, for a surface that does
        /// not see the outcome). Never throws.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="statusCode">The node's status code, or null when not observed.</param>
        /// <exception cref="ArgumentNullException"><paramref name="state"/> is null.</exception>
        public void AuditAccepted(RestRequestState state, int? statusCode)
        {
            ArgumentNullException.ThrowIfNull(state);
            AuditService? audit = Audit;
            if (audit == null) return;
            if (statusCode != null && (statusCode.Value < 200 || statusCode.Value >= 300)) return;
            AuditRecord? accepted = state.AcceptedAudit;
            if (accepted != null)
            {
                state.AcceptedAudit = null;
                accepted.StatusCode = statusCode;
                audit.Post(accepted);
            }

            RequestContext? context = state.VersionDeleteContext;
            if (context == null) return;
            state.VersionDeleteContext = null;
            AuditRecord record = VersionDeleteAudit.Record(context, context.TenantId, state.Target?.Id, statusCode);
            audit.Post(record);
        }

        /// <summary>
        /// Record or forget the snapshot or backup ownership a request waits for
        /// (<see cref="RestRequestState.AcceptedOwnership"/>) once the node accepted it (2xx). Never throws.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="statusCode">The node's status code.</param>
        /// <param name="result">The node's answer (the response object), or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="state"/> is null.</exception>
        public async Task SettleOwnershipAsync(RestRequestState state, int? statusCode, JsonNode? result, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(state);
            PendingOwnership? pending = state.AcceptedOwnership;
            state.AcceptedOwnership = null;
            OwnershipService? ownership = Ownership;
            if (pending == null || ownership == null) return;
            if (statusCode == null || statusCode.Value < 200 || statusCode.Value >= 300) return;
            try
            {
                if (pending.ForgetId != null)
                {
                    await ownership.ForgetAsync(pending.Kind, pending.ForgetId, token).ConfigureAwait(false);
                    return;
                }

                JsonObject? obj = result as JsonObject;
                string? id = obj == null || pending.Property == null ? null : RestPayload.GetString(obj, pending.Property);
                await ownership.RecordAsync(pending.Kind, pending.Container, id, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Logging?.Warn("[RestSurface] ownership not settled: " + e.Message);
            }
        }

        /// <summary>
        /// Forward a request to a node: credentials removed, the path and query rewritten, the response transformed
        /// according to <see cref="RestRequestState.Mode"/>.
        /// </summary>
        /// <param name="state">Request state, with <see cref="RestRequestState.Mode"/> set.</param>
        /// <param name="context">Request.</param>
        /// <param name="path">Path sent to the node, or null to keep the received one.</param>
        /// <param name="query">Query sent to the node (without <c>?</c>), or null to keep the received one.</param>
        /// <param name="list">A list route: a response too large to rewrite is a 502 rather than relayed.</param>
        /// <returns>The decision. Never null.</returns>
        public GatewayDecision Forward(RestRequestState state, RequestContext context, string? path, string? query, bool list)
        {
            Fill(state, context);
            GatewayDecision decision = GatewayDecision.Continue();
            if (path != null) decision.RewritePath = path;
            if (query != null) decision.RewriteQuery = query;
            foreach (string header in CredentialHeaders) decision.RemoveHeader(header);
            // It names a client of the file-state routes, which are for system administrators, and '*' turns the share mode checks off.
            if (!context.IsAdmin) decision.RemoveHeader(PepperX.Core.Constants.FileClientHeader);
            decision.Identity = (context.TenantId ?? String.Empty) + "/" + (context.Authentication.PrincipalId ?? String.Empty);
            decision.State = state;
            decision.CaptureBodies = false;
            if (!String.IsNullOrEmpty(state.RequestType)) decision.AddHistoryTag("rest.request_type", state.RequestType);
            switch (state.Mode)
            {
                case RestRewriteModeEnum.None:
                case RestRewriteModeEnum.Headers:
                    decision.ResponseMode = GatewayResponseModeEnum.HeadersOnly;
                    break;
                case RestRewriteModeEnum.ErrorsOnly:
                    decision.ResponseMode = GatewayResponseModeEnum.Buffered;
                    decision.ResponseBufferLimitBytes = Options.ErrorBufferLimitBytes;
                    decision.OnUnbufferableResponse = UnbufferableResponseEnum.PassThrough;
                    break;
                default:
                    decision.ResponseMode = GatewayResponseModeEnum.Buffered;
                    decision.ResponseBufferLimitBytes = Options.ResponseBufferLimitBytes;
                    decision.OnUnbufferableResponse = list ? UnbufferableResponseEnum.Fail502 : UnbufferableResponseEnum.PassThrough;
                    break;
            }

            return decision;
        }

        /// <summary>
        /// Read a buffered JSON object body (W8.1). An absent body is an empty object.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="body">The body, or null when refused.</param>
        /// <returns>A refusal (413 too large, 411 not buffered, 400 not a JSON object, or one with a repeated property), or null when
        /// <paramref name="body"/> is set.</returns>
        public GatewayDecision? ReadJson(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, out JsonObject? body)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            body = null;
            switch (gateway.BodyState)
            {
                case GatewayBodyStateEnum.None:
                    body = new JsonObject();
                    return null;
                case GatewayBodyStateEnum.TooLarge:
                    return Error(state, context, 413, "PayloadTooLarge", "The body is larger than DataPlane.RestProtocol.DecisionBodyLimitBytes (" + Options.DecisionBodyLimitBytes.ToString(CultureInfo.InvariantCulture) + " bytes).");
                case GatewayBodyStateEnum.OverBudget:
                    return Error(state, context, 503, "Unavailable", "Warden is inspecting too many large bodies at once (DataPlane.HookBufferBudgetBytes); retry shortly.", 1);
                case GatewayBodyStateEnum.Buffered:
                    string? repeated;
                    body = RestPayload.ParseObject(gateway.Body, out repeated);
                    if (repeated != null) return Error(state, context, 400, "BadRequest", StrictJson.RepeatedMessage(repeated));
                    if (body == null) return Error(state, context, 400, "BadRequest", "The body must be a JSON object.");
                    return null;
                default:
                    return Error(state, context, 411, "LengthRequired", "This route needs a body sent with Content-Length so Warden can inspect it.");
            }
        }

        /// <summary>
        /// The request's query parameters, decoded from the raw query string (<c>+</c> is a space, percent escapes are
        /// UTF-8), so values can be compared and re-encoded without double escaping.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <returns>The parameters, in order. Never null.</returns>
        public static NameValueCollection Query(GatewayDecisionContext gateway)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            NameValueCollection query = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            string raw = gateway.QueryString ?? String.Empty;
            if (raw.StartsWith("?", StringComparison.Ordinal)) raw = raw.Substring(1);
            foreach (string pair in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = pair.IndexOf('=');
                string key = Decode(equals < 0 ? pair : pair.Substring(0, equals));
                string value = equals < 0 ? String.Empty : Decode(pair.Substring(equals + 1));
                query.Add(key, value);
            }

            return query;
        }

        private static string Decode(string text)
        {
            try
            {
                return Uri.UnescapeDataString(text.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return text;
            }
        }

        /// <summary>
        /// The bypass a request holds without RBAC (W5.5): an administrator, a user with <c>IsAdmin</c>, or a tenant
        /// administrator in its own tenant.
        /// </summary>
        /// <param name="context">Request, authenticated.</param>
        /// <returns>The bypass name, or null.</returns>
        public static string? BypassOf(RequestContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (context.Authentication.PrincipalType == PrincipalTypeEnum.Administrator) return AuthorizationEvaluator.BypassAdministrator;
            if (context.IsAdmin) return AuthorizationEvaluator.BypassIsAdmin;
            if (context.IsTenantAdmin) return AuthorizationEvaluator.BypassIsTenantAdmin;
            return null;
        }

        /// <summary>
        /// Refuse a request because the caller can reach none of the containers it named, auditing the denial like any
        /// other.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">Operation.</param>
        /// <param name="reason">Reason.</param>
        /// <returns>The decision. Never null.</returns>
        public GatewayDecision DeniedNone(RestRequestState state, RequestContext context, OperationScope scope, string reason)
        {
            AuthorizationDecision decision = RecordDenial(context, scope, reason);
            return Denied(state, context, scope, decision);
        }

        /// <summary>
        /// Record a denial Warden decided without the evaluator (the caller can reach none of the containers it named, an
        /// MCP session that belongs to someone else): the request context is filled, the denial audited and counted.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="scope">Operation.</param>
        /// <param name="reason">Reason.</param>
        /// <returns>The implicit denial. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="scope"/> is null.</exception>
        public AuthorizationDecision RecordDenial(RequestContext context, OperationScope scope, string reason)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(scope);
            AuthorizationDecision decision = AuthorizationDecision.Deny(PepperX.Warden.Core.Enums.AuthorizationResultEnum.DeniedImplicit, reason);
            context.RequestType = scope.RequestType;
            context.Authorization.ResourceType = scope.ResourceType;
            context.Authorization.OperationType = scope.OperationType;
            context.Authorization.Result = decision.Result;
            try
            {
                Authorization.AuditSink?.Denied(context, scope, decision);
            }
            catch (Exception ex)
            {
                Logging?.Warn("[RestSurface] audit sink failed: " + ex.Message);
            }

            WardenTelemetry.RecordAuthorization(decision.Result, scope.RequestType);
            return decision;
        }

        /// <summary>
        /// Account an authenticated request Warden answers 404 because what it names is not in the caller's tenant (a
        /// container, backup, or route): the same answer another tenant's resource gets, so it is audited as a denial
        /// with the <c>NotFound</c> result. Unauthenticated requests are ignored.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="scope">Operation, or null when unknown.</param>
        /// <param name="reason">What was not found.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public void AuditNotFound(RequestContext context, OperationScope? scope, string reason)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (!context.IsAuthenticated) return;
            try
            {
                Authorization.AuditSink?.NotFound(context, scope, reason);
            }
            catch (Exception ex)
            {
                Logging?.Warn("[RestSurface] audit sink failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Copy the principal into the request state for request history.
        /// </summary>
        /// <param name="state">State.</param>
        /// <param name="context">Request.</param>
        public static void Fill(RestRequestState state, RequestContext context)
        {
            state.TenantId = context.TenantId;
            state.UserId = context.UserId;
            state.PrincipalName = RequestHistoryState.PrincipalNameOf(context);
        }
    }
}
