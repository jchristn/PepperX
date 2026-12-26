namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// Classifies one JSON-RPC message of an authenticated MCP caller with the operation scope map and decides what
    /// happens to it (W10.2, W13.1): unmapped methods and tools are refused and audited (D6); system tools need a system
    /// administrator; tool calls of a caller with a tenant are routed through <see cref="McpToolRouter"/>, which
    /// authorizes them and rewrites their container arguments in place; <c>tools/list</c> records the tools the caller
    /// may see. Shared by MCP over HTTP and MCP over TCP; the protocol comes from <see cref="RequestContext.Protocol"/>.
    /// Thread-safe.
    /// </summary>
    public sealed class McpMessageClassifier
    {
        /// <summary>
        /// Tool router.
        /// </summary>
        public McpToolRouter Router { get; }

        /// <summary>
        /// Tool catalog for <c>tools/list</c>.
        /// </summary>
        public McpToolCatalog Catalog { get; }

        private const string _ScriptsDenied = "MCP runs no scripts";
        private readonly RestSurface _Surface;
        private readonly string _TenantHint;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared data plane services.</param>
        /// <param name="tenantHint">The error message telling a system administrator without a tenant how to name
        /// one on this transport.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public McpMessageClassifier(RestSurface surface, string tenantHint)
        {
            _Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            _TenantHint = tenantHint ?? throw new ArgumentNullException(nameof(tenantHint));
            Router = new McpToolRouter(surface);
            Catalog = new McpToolCatalog(surface);
        }

        /// <summary>
        /// Decide one message. A forwarded tool call has its arguments rewritten in place.
        /// </summary>
        /// <param name="message">The message.</param>
        /// <param name="state">Request state: containers touched, reply plans, and the tools list are recorded here.</param>
        /// <param name="context">The authenticated request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<McpOutcome> ClassifyAsync(McpMessage message, McpRequestState state, RequestContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(context);
            switch (message.Kind)
            {
                case McpMessageKindEnum.Invalid:
                    return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidRequest, "Invalid request."));
                case McpMessageKindEnum.Response:
                    // PepperX sends no server requests the caller answers here; the transport decides what to do with one.
                    return McpOutcome.Drop();
            }

            bool call = String.Equals(message.Method, "tools/call", StringComparison.Ordinal);
            OperationScope scope = OperationScopeMap.ClassifyMcp(message.Method, message.ToolName);
            if (call && (message.ToolName == null || message.Arguments == null))
            {
                return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidParams, "Invalid params: tools/call needs a name and an arguments object."));
            }

            if (!scope.IsMapped || scope.Gate == OperationGateEnum.Anonymous)
            {
                await AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                if (call) return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidParams, "Unknown tool: " + message.ToolName));
                return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.MethodNotFound, "Method not found: " + message.Method));
            }

            if (!call)
            {
                if (String.Equals(message.Method, "initialize", StringComparison.Ordinal)) state.BindSession = true;
                if (String.Equals(message.Method, "tools/list", StringComparison.Ordinal))
                {
                    state.AllowedTools = await Catalog.AllowedAsync(context, token).ConfigureAwait(false);
                    return McpOutcome.Send(McpReplyPlanEnum.ToolsList);
                }

                return McpOutcome.Send(McpReplyPlanEnum.None);
            }

            if (String.Equals(message.ToolName, "pepperx_analytics", StringComparison.Ordinal))
            {
                OperationScope view = OperationScopeMap.ClassifyAnalyticsView(RestPayload.GetString(message.Arguments!, "view"));
                if (view.IsMapped && view.Gate == OperationGateEnum.SystemOnly) scope = view;
            }

            // pepperx_object_delete with a versionId (any spelling) removes that version for good (D3).
            scope = OperationScopeMap.WithVersionId(scope, RestPayload.Get(message.Arguments!, "versionId") != null);

            if (scope.Gate == OperationGateEnum.SystemOnly)
            {
                AuthorizationDecision system = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                if (!system.IsPermitted) return Router.Denied(message, context, scope, system);
                if (FileHoldAudit.IsRelease(scope.RequestType))
                {
                    // Recorded when it is forwarded, without the node's status, like the permanent delete of a version.
                    await state.TakeSlotAsync(token).ConfigureAwait(false);
                    state.AcceptedAudit = FileHoldAudit.Record(context, message.Arguments!);
                    _Surface.AuditAccepted(state, null);
                }

                return McpOutcome.Send(McpReplyPlanEnum.None);
            }

            if (String.IsNullOrEmpty(context.TenantId))
            {
                if (state.Raw)
                {
                    AuthorizationDecision raw = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                    if (!raw.IsPermitted) return Router.Denied(message, context, scope, raw);
                    if (scope.IsPayloadDependent && RestPayload.ConcernsScripts(message.Arguments!))
                    {
                        return Router.Denied(message, context, OperationScopeMap.Unmapped, _Surface.RecordDenial(context, OperationScopeMap.Unmapped, _ScriptsDenied));
                    }

                    return McpOutcome.Send(McpReplyPlanEnum.None);
                }

                return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.TenantRequired, _TenantHint));
            }

            Stopwatch rewrite = Stopwatch.StartNew();
            McpOutcome routed;
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteIn))
            {
                routed = await Router.RouteAsync(message, scope, state, context, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(context.Protocol, RequestStageEnum.Rewrite, rewrite.Elapsed.TotalSeconds);
            return routed;
        }

        private Task<AuthorizationDecision> AuthorizeAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token)
        {
            return _Surface.AuthorizeAsync(context, scope, resourceId, context.Protocol, token);
        }
    }
}
