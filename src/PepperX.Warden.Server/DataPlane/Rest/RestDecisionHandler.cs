namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;

    /// <summary>
    /// The REST surface's decision handler and response transform (W8). For every request: classify it with the
    /// operation scope map (anything unmapped is never forwarded, D6; a method and path PepperX does not serve answers
    /// 404 NotFound, UT-13), authenticate it (W4), resolve the tenant, resolve the
    /// containers it names in the tenant's namespace (W7), authorize every operation it carries (W5; payload-dependent
    /// routes are classified from the body), then forward it with backend container names in the path, query, body,
    /// and <c>x-pepperx-copy-source</c>, or answer it here (container create, delete, list, and RESP index; token
    /// routes and health come earlier, from <see cref="DataPlaneGate"/>). Responses are rewritten back to frontend
    /// names (SB-E5). System administrator routes (<c>/v1.0/admin/*</c>, node request history) are forwarded unchanged
    /// for administrators only (Q9). Thread-safe.
    /// </summary>
    public sealed class RestDecisionHandler
    {
        /// <summary>
        /// Shared services.
        /// </summary>
        public RestSurface Surface { get; }

        private const string _Header = "[RestDecisionHandler] ";
        private static readonly HashSet<string> _ListTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "ObjectList", "ObjectEnumerate", "ObjectVersionList", "ObjectVersionEnumerate", "MultipartList", "MultipartListParts", "SearchIndexList"
        };

        private const string _PreflightMethods = "GET, HEAD, PUT, POST, PATCH, DELETE, OPTIONS";

        // The node's version headers stay readable from a browser even when a node does not expose them itself.
        private const string _ExposedHeaders = CorsPolicy.ExposedHeaders + ", x-pepperx-version-id, x-pepperx-delete-marker";
        private const string _PreflightHeaders = "Authorization, Content-Type, x-token, x-access-key, x-secret-key, x-signature, x-date, x-nonce, x-tenant-guid, x-content-sha256";

        private readonly RestContainerApi _Containers;
        private readonly RestCollectionRoutes _Collections;
        private readonly RestSnapshotRoutes _Snapshots;
        private DataPlaneGate? _Gate = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        public RestDecisionHandler(RestSurface surface)
        {
            Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            _Containers = new RestContainerApi(surface);
            _Collections = new RestCollectionRoutes(surface, _Containers);
            _Snapshots = new RestSnapshotRoutes(surface, _Containers);
        }

        /// <summary>
        /// Register the decision handler and the response transform under <see cref="DataPlaneIds.RestHandler"/>.
        /// </summary>
        /// <param name="gate">Gate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="gate"/> is null.</exception>
        public void Register(DataPlaneGate gate)
        {
            ArgumentNullException.ThrowIfNull(gate);
            _Gate = gate;
            gate.Register(DataPlaneIds.RestHandler, DecideAsync);
            gate.RegisterTransform(DataPlaneIds.RestHandler, TransformAsync);
        }

        /// <summary>
        /// Decide one REST request.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="gateway"/> is null.</exception>
        public async Task<GatewayDecision> DecideAsync(GatewayDecisionContext gateway, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            RequestContext context = GatewayRequestBuilder.Context(gateway, ProtocolEnum.Rest);
            RestRequestState state = new RestRequestState();
            state.FrontendPath = gateway.Path;
            state.Origin = gateway.Headers.Get("Origin");
            if (_Gate != null) state.Slot = cancel => _Gate.TakeSlotAsync(gateway, context.TenantId ?? String.Empty, cancel);
            try
            {
                return await DecideCoreAsync(gateway, context, state, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not TenantShareException)
            {
                Surface.Logging?.Warn(_Header + "request " + context.RequestId + " failed: " + ex.GetType().Name + ": " + ex.Message);
                return Surface.Error(state, context, 500, "InternalError", "The request could not be processed.");
            }
        }

        /// <summary>
        /// Transform one forwarded response: the node's CORS headers replaced with Warden's policy, then backend names to
        /// frontend names in headers, and in bodies according to the request's <see cref="RestRewriteModeEnum"/>.
        /// </summary>
        /// <param name="response">Response context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="response"/> is null.</exception>
        public async Task TransformAsync(GatewayResponseContext response, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(response);
            RestRequestState? state = response.State as RestRequestState;
            if (state == null) return;
            CorsPolicy.ReplaceForwarded(response.Headers, Surface.CorsOrigins(), state.Origin, _ExposedHeaders);
            Surface.AuditAccepted(state, response.OriginStatusCode);
            if (state.AcceptedOwnership != null)
            {
                bool hasBody = response.Mode == GatewayResponseModeEnum.Buffered && response.Body != null && response.Body.Length > 0;
                JsonObject? answer = hasBody ? RestPayload.ParseObject(response.Body!) : null;
                await Surface.SettleOwnershipAsync(state, response.OriginStatusCode, answer, token).ConfigureAwait(false);
            }

            string? denials = response.Headers.Get(RestScripts.DenialsHeader);
            response.Headers.Remove(RestScripts.DenialsHeader);
            RestScriptCall? script = state.TakeScript();
            if (script != null && Surface.Scripts!.Report(script, denials, response.OriginStatusCode, response.Mode == GatewayResponseModeEnum.Buffered ? response.GetBodyText() : null))
            {
                if (response.Mode == GatewayResponseModeEnum.Buffered)
                {
                    response.StatusCode = 403;
                    response.ReplaceBodyText(Surface.ErrorJson(script.Context.RequestId, AuthorizationFailure.DeniedCode, RestScripts.UnavailableMessage), PepperX.Warden.Core.Constants.JsonContentType);
                }

                return;
            }

            if (state.Mode == RestRewriteModeEnum.None) return;
            Stopwatch watch = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteOut))
            {
                try
                {
                    Transform(response, state);
                }
                catch (Exception)
                {
                    WardenTelemetry.RecordRewriteError(ProtocolEnum.Rest);
                    throw;
                }
            }

            WardenTelemetry.RecordStage(ProtocolEnum.Rest, RequestStageEnum.Rewrite, watch.Elapsed.TotalSeconds);
            return;
        }

        private void Transform(GatewayResponseContext response, RestRequestState state)
        {
            bool buffered = response.Mode == GatewayResponseModeEnum.Buffered && response.Body != null && response.Body.Length > 0;
            if (state.Mode == RestRewriteModeEnum.OpenApi)
            {
                if (!buffered || response.StatusCode >= 300) return;
                string? document = response.GetBodyText();
                string rewritten = RestOpenApi.Rewrite(document);
                if (!String.Equals(rewritten, document, StringComparison.Ordinal)) response.ReplaceBodyText(rewritten, response.ContentType);
                return;
            }

            foreach (string? key in response.Headers.AllKeys)
            {
                if (key == null) continue;
                string? value = response.Headers.Get(key);
                if (String.IsNullOrEmpty(value)) continue;
                string replaced = Surface.Rewriter.RewriteText(value, state.Containers);
                if (!ReferenceEquals(replaced, value)) response.Headers.Set(key, replaced);
            }

            if (!buffered || state.Mode == RestRewriteModeEnum.Headers) return;
            bool error = response.StatusCode >= 400;
            if (state.Mode == RestRewriteModeEnum.ErrorsOnly && !error) return;
            string? text = response.GetBodyText();
            if (error && state.HidesCluster && text != null)
            {
                JsonObject? failure = RestPayload.ParseObject(Encoding.UTF8.GetBytes(text));
                StorageChanges.HideCluster(failure);
                if (failure != null) response.ReplaceBodyText(text = RestPayload.ToText(failure), response.ContentType);
            }

            if (!error && state.VisiblePolicies != null && text != null)
            {
                JsonObject? protection = RestPayload.ParseObject(Encoding.UTF8.GetBytes(text));
                StorageChanges.HidePolicy(protection, state.VisiblePolicies);
                if (protection != null) response.ReplaceBodyText(text = RestPayload.ToText(protection), response.ContentType);
            }

            string result = Surface.Rewriter.RewriteJson(text, state.Containers, !error && state.DropUnmapped, state.Target);
            if (!ReferenceEquals(result, text)) response.ReplaceBodyText(result, response.ContentType);
        }

        private async Task<GatewayDecision> DecideCoreAsync(GatewayDecisionContext gateway, RequestContext context, RestRequestState state, CancellationToken token)
        {
            string method = gateway.Method.ToUpperInvariant();
            if (method == "OPTIONS") return Preflight(gateway, state, context);

            RouteTemplate? route = null;
            Dictionary<string, string>? parameters = null;
            Stopwatch classify = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Classify))
            {
                foreach (RouteTemplate candidate in OperationScopeMap.RestRoutes)
                {
                    if (candidate.TryMatch(method, gateway.Path, out parameters))
                    {
                        route = candidate;
                        break;
                    }
                }
            }

            WardenTelemetry.RecordStage(ProtocolEnum.Rest, RequestStageEnum.Classify, classify.Elapsed.TotalSeconds);
            OperationScope scope = route?.Scope ?? OperationScopeMap.Unmapped;
            if (String.Equals(scope.RequestType, "ObjectDelete", StringComparison.Ordinal))
            {
                // DELETE .../object?versionId= removes that version for good: ObjectVersion:Delete (D3).
                string? versionId = RestSurface.Query(gateway).Get("versionId");
                scope = OperationScopeMap.WithVersionId(scope, versionId != null);
                if (versionId != null) VersionDeleteAudit.Add(context, versionId);
            }

            state.RequestType = scope.RequestType;
            if (route != null && scope.Gate == OperationGateEnum.Anonymous) return Anonymous(gateway, state, context, route, scope);

            AuthenticationOutcome outcome;
            AuthenticationRequest authentication = GatewayRequestBuilder.Authentication(gateway, ProtocolEnum.Rest);
            if (route != null) authentication.RequestType = scope.RequestType;
            Stopwatch authWatch = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Authenticate))
            {
                outcome = await Surface.Authentication.AuthenticateAsync(authentication, context, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.Rest, RequestStageEnum.Authenticate, authWatch.Elapsed.TotalSeconds);
            if (!outcome.Continue)
            {
                return Surface.Error(state, context, outcome.StatusCode, outcome.ErrorCode ?? (outcome.StatusCode == 401 ? AuthorizationFailure.NotAuthenticatedCode : outcome.StatusCode == 429 ? "TooManyRequests" : "BadRequest"), outcome.Message ?? "Authentication failed.", outcome.RetryAfterSeconds);
            }

            // A method and path PepperX itself does not serve is a 404 for an authenticated caller (UT-13); anonymous
            // callers are still refused before Warden says anything about its routes.
            if (route == null && context.IsAuthenticated) return Surface.UnknownRoute(state, context, gateway.Method, gateway.Path);
            if (route == null || !context.IsAuthenticated)
            {
                AuthorizationDecision refused = await Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                return Surface.Denied(state, context, scope, refused);
            }

            if (scope.Gate == OperationGateEnum.Authenticated)
            {
                // Token and whoami routes are answered by the gate before this handler; nothing else is forwarded
                // on authentication alone.
                return Surface.Error(state, context, 404, "NotFound", "No route matches " + gateway.Method + " " + gateway.Path + ".");
            }

            if (scope.Gate == OperationGateEnum.SystemOnly)
            {
                AuthorizationDecision system = await Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                if (!system.IsPermitted) return Surface.Denied(state, context, scope, system);
                state.Mode = RestRewriteModeEnum.None;
                string? changed = null;
                parameters?.TryGetValue("id", out changed);
                state.AcceptedAudit = StorageChanges.NodeRecord(context, scope.RequestType, changed);
                if (FileHoldAudit.IsRelease(scope.RequestType))
                {
                    JsonObject? release;
                    GatewayDecision? unread = Surface.ReadJson(gateway, state, context, out release);
                    if (unread != null) return unread;
                    state.AcceptedAudit = FileHoldAudit.Record(context, release!);
                }

                return Surface.Forward(state, context, CanonicalPath(route, gateway.Path, null), null, false);
            }

            if (String.IsNullOrEmpty(context.TenantId))
            {
                if (context.IsAdmin && !Surface.RequireTenantHeaderForAdmins)
                {
                    AuthorizationDecision raw = await Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                    if (!raw.IsPermitted) return Surface.Denied(state, context, scope, raw);
                    if (scope.IsPayloadDependent)
                    {
                        // The rules for a script belong to a tenant, so there are none to send.
                        JsonObject? payload;
                        GatewayDecision? unreadable = Surface.ReadJson(gateway, state, context, out payload);
                        if (unreadable != null) return unreadable;
                        if (RestPayload.ConcernsScripts(payload!)) return Surface.DeniedNone(state, context, OperationScopeMap.Unmapped, RestScripts.TenantNeeded);
                    }

                    state.Mode = RestRewriteModeEnum.None;
                    return Surface.Forward(state, context, CanonicalPath(route, gateway.Path, null), null, false);
                }

                return Surface.Error(state, context, 400, "TenantRequired", "Name the tenant with the x-tenant-guid header.");
            }

            switch (scope.RequestType)
            {
                case "ContainerCreate":
                    return await _Containers.CreateAsync(gateway, state, context, scope, token).ConfigureAwait(false);
                case "ContainerList":
                case "ContainerEnumerate":
                    return await _Containers.ListAsync(gateway, state, context, scope, token).ConfigureAwait(false);
                case "SearchEnumerate":
                    return await _Collections.SearchAsync(gateway, state, context, scope, token).ConfigureAwait(false);
                case "Analytics":
                    return await _Collections.AnalyticsAsync(gateway, state, context, scope, CanonicalPath(route, gateway.Path, null), token).ConfigureAwait(false);
                case "BackupList":
                case "BackupEnumerate":
                    return await _Collections.BackupListAsync(gateway, state, context, scope, token).ConfigureAwait(false);
                case "BackupCreate":
                    return await _Collections.BackupCreateAsync(gateway, state, context, scope, token).ConfigureAwait(false);
                case "BackupRead":
                case "BackupDelete":
                case "BackupRestore":
                    return await _Collections.BackupByIdAsync(gateway, state, context, scope, parameters!["id"], CanonicalPath(route, gateway.Path, null), token).ConfigureAwait(false);
                case "SnapshotListAll":
                case "SnapshotEnumerateAll":
                    return await _Snapshots.ListAllAsync(gateway, state, context, scope, token).ConfigureAwait(false);
                case "SnapshotReadById":
                case "SnapshotDeleteById":
                    return await _Snapshots.ByIdAsync(gateway, state, context, scope, parameters!["id"], CanonicalPath(route, gateway.Path, null), token).ConfigureAwait(false);
            }

            if (parameters != null && parameters.ContainsKey("container") && RestSnapshotRoutes.Handles(scope.RequestType))
            {
                return await _Snapshots.ContainerRouteAsync(gateway, state, context, route, scope, parameters, token).ConfigureAwait(false);
            }

            string? name;
            if (parameters != null && parameters.TryGetValue("container", out name)) return await ContainerRouteAsync(gateway, state, context, route, scope, name, token).ConfigureAwait(false);

            // A tenant route Warden has no rewrite for: never forwarded (D6).
            AuthorizationDecision unknown = await Surface.AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
            return Surface.Denied(state, context, OperationScopeMap.Unmapped, unknown);
        }

        private async Task<GatewayDecision> ContainerRouteAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, RouteTemplate route, OperationScope scope, string name, CancellationToken token)
        {
            if (scope.RequestType == "ContainerDelete") return await _Containers.DeleteAsync(gateway, state, context, scope, name, token).ConfigureAwait(false);
            if (scope.RequestType == "ContainerUpdateRespIndex") return await _Containers.SetRespIndexAsync(gateway, state, context, scope, name, token).ConfigureAwait(false);

            string tenantId = context.TenantId!;
            List<OperationScope> scopes = new List<OperationScope>();
            JsonObject? body = null;
            ScriptingSettings? scripting = scope.IsPayloadDependent ? Surface.Scripts?.Current() : null;
            if (scope.IsPayloadDependent)
            {
                GatewayDecision? refusal = Surface.ReadJson(gateway, state, context, out body);
                if (refusal != null) return refusal;
                if (scope.RequestType == "Command") scopes.Add(RestPayload.ClassifyCommand(body!, scripting != null));
                else scopes.AddRange(RestPayload.ClassifyTransaction(body!, scripting != null));
                foreach (OperationScope s in scopes)
                {
                    if (!s.IsMapped)
                    {
                        AuthorizationDecision unmapped = await Surface.AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                        return Surface.Denied(state, context, OperationScopeMap.Unmapped, unmapped);
                    }
                }
            }
            else
            {
                scopes.Add(scope);
                if (String.Equals(scope.RequestType, OperationScopeMap.FileRenameRequestType, StringComparison.Ordinal))
                {
                    // FP6: a rename that replaces its target also removes that target, so it needs Object:Delete too.
                    GatewayDecision? refusal = Surface.ReadJson(gateway, state, context, out body);
                    if (refusal != null) return refusal;
                    if (RestPayload.GetBool(body!, "Replace")) scopes.Add(OperationScopeMap.FileRenameReplace);
                }
            }

            OperationScope? script = scripting == null ? null : RestScripts.ScopeOf(scopes);
            if (script != null) scopes.Add(OperationScopeMap.ScriptContainer);
            FrontendContainer? container = await Surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            if (container == null)
            {
                if (scope.IsPayloadDependent && Writes(scopes) && ContainerNameRules.IsValidName(name))
                {
                    // The command interface creates its container on the first write, as RESP does (W7.2).
                    await state.TakeSlotAsync(token).ConfigureAwait(false);
                    ContainerOperationResult created = await Surface.Provisioning.CreateAsync(context, name, null, null, token).ConfigureAwait(false);
                    container = created.IsSuccess ? created.Container : null;
                    if (container == null && created.Outcome == ContainerOperationResultEnum.Conflict) container = await Surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
                    if (container == null) return _Containers.Failure(state, context, created, ContainerProvisioningService.CreateScope);
                }
                else
                {
                    AuthorizationDecision missing = await Surface.AuthorizeAsync(context, scopes[0], null, token).ConfigureAwait(false);
                    if (!missing.IsPermitted) return Surface.Denied(state, context, scopes[0], missing);
                    return Surface.Error(state, context, 404, "NotFound", "The container does not exist.");
                }
            }

            int? respIndex = scope.ResourceType == ResourceTypeEnum.Container ? await Surface.RespIndexes.GetIndexAsync(tenantId, container.Id, token).ConfigureAwait(false) : null;
            state.Target = state.Touch(container, respIndex);
            HashSet<string> checkedScopes = new HashSet<string>(StringComparer.Ordinal);
            foreach (OperationScope s in scopes)
            {
                if (!checkedScopes.Add(s.ResourceType + ":" + s.OperationType)) continue;
                AuthorizationDecision decision = await Surface.AuthorizeAsync(context, s, s.ResourceType == ResourceTypeEnum.Script ? null : container.Id, token).ConfigureAwait(false);
                if (!decision.IsPermitted) return Surface.Denied(state, context, s, decision);
            }

            if (scope.ResourceType == ResourceTypeEnum.ObjectVersion) state.VersionDeleteContext = context;

            string? copySource = null;
            string? rawCopy = gateway.Headers.Get("x-pepperx-copy-source");
            if (rawCopy != null)
            {
                RestResolution source = await CopySourceAsync(state, context, rawCopy, token).ConfigureAwait(false);
                if (source.Container == null) return source.Refusal!;
                string trimmed = rawCopy.TrimStart('/');
                int slash = trimmed.IndexOf('/');
                copySource = source.Container.BackendName + trimmed.Substring(slash);
            }

            byte[]? replacement = null;
            if (script != null)
            {
                // A script call that is never forwarded must not be audited as one whose answer was lost.
                await state.TakeSlotAsync(token).ConfigureAwait(false);
                state.Script = await Surface.Scripts!.ApplyAsync(body!, scope.RequestType == "Transaction", context, container, script, scripting!, token).ConfigureAwait(false);
                if (state.Script == null)
                {
                    RestScripts.NotConfirmed(Surface, context, script);
                    return Surface.Error(state, context, 403, AuthorizationFailure.DeniedCode, RestScripts.UnavailableMessage);
                }

                replacement = RestPayload.ToBytes(body!);
            }

            await StorageChanges.LimitPoliciesAsync(Surface, state, context, scope.RequestType, container.TenantId, token).ConfigureAwait(false);
            if (scope.RequestType == StorageChanges.ProtectionUpdate)
            {
                GatewayDecision? refusal = Surface.ReadJson(gateway, state, context, out body);
                if (refusal == null) refusal = await StorageChanges.CheckProtectionAsync(Surface, state, context, container, body!, token).ConfigureAwait(false);
                if (refusal != null) return refusal;
                replacement = RestPayload.ToBytes(body!);
            }

            if (scope.RequestType == "ObjectEnumerate" || scope.RequestType == "ObjectVersionEnumerate")
            {
                GatewayDecision? refusal = Surface.ReadJson(gateway, state, context, out body);
                if (refusal != null) return refusal;
                RestPayload.Remove(body!, "Containers");
                RestPayload.Remove(body!, "Names");
                int? max = RestPayload.GetInt(body!, "MaxResults");
                if (max != null && max.Value > Surface.Options.MaxListResults) RestPayload.Set(body!, "MaxResults", Surface.Options.MaxListResults);
                replacement = RestPayload.ToBytes(body!);
            }

            string? query = null;
            if (scope.RequestType == "ObjectList" || scope.RequestType == "ObjectVersionList") query = CapMaxResults(RestSurface.Query(gateway), gateway.QueryString);

            string method = gateway.Method.ToUpperInvariant();
            if (method == "HEAD" || scope.RequestType == "ObjectRead") state.Mode = RestRewriteModeEnum.Headers;
            else if (scope.IsPayloadDependent || scope.RequestType == OperationScopeMap.FileZipRequestType) state.Mode = RestRewriteModeEnum.ErrorsOnly;
            else state.Mode = RestRewriteModeEnum.Json;

            Stopwatch rewrite = Stopwatch.StartNew();
            GatewayDecision forward;
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteIn))
            {
                forward = Surface.Forward(state, context, CanonicalPath(route, gateway.Path, container.BackendName), query, _ListTypes.Contains(scope.RequestType));
                if (copySource != null) forward.SetHeader("x-pepperx-copy-source", copySource);
                if (replacement != null) forward.ReplaceBody(replacement, PepperX.Warden.Core.Constants.JsonContentType);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.Rest, RequestStageEnum.Rewrite, rewrite.Elapsed.TotalSeconds);
            return forward;
        }

        private async Task<RestResolution> CopySourceAsync(RestRequestState state, RequestContext context, string header, CancellationToken token)
        {
            RestResolution resolution = new RestResolution();
            OperationScope read = OperationScopeMap.ClassifyRest("GET", "/v1.0/containers/c/object", out _);
            string trimmed = header.Trim().TrimStart('/');
            int slash = trimmed.IndexOf('/');
            if (slash <= 0 || slash == trimmed.Length - 1)
            {
                resolution.Refusal = Surface.Error(state, context, 400, "BadRequest", "x-pepperx-copy-source must be {container}/{key}.");
                return resolution;
            }

            FrontendContainer? source = await Surface.Namespace.ResolveAsync(context.TenantId!, Uri.UnescapeDataString(trimmed.Substring(0, slash)), token).ConfigureAwait(false);
            AuthorizationDecision decision = await Surface.AuthorizeAsync(context, read, source?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) resolution.Refusal = Surface.Denied(state, context, read, decision);
            else if (source == null) resolution.Refusal = Surface.Error(state, context, 404, "NotFound", "The copy source container does not exist.");
            else
            {
                state.Touch(source);
                resolution.Container = source;
            }

            return resolution;
        }

        private GatewayDecision Anonymous(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, RouteTemplate route, OperationScope scope)
        {
            if (scope.RequestType.StartsWith("Token", StringComparison.Ordinal) || scope.RequestType == "Health")
            {
                return Surface.Error(state, context, 404, "NotFound", "No route matches " + gateway.Method + " " + gateway.Path + ".");
            }

            state.Mode = scope.RequestType == "OpenApi" && route.Template == "/openapi.json" ? RestRewriteModeEnum.OpenApi : RestRewriteModeEnum.None;
            return Surface.Forward(state, context, CanonicalPath(route, gateway.Path, null), null, false);
        }

        private GatewayDecision Preflight(GatewayDecisionContext gateway, RestRequestState state, RequestContext context)
        {
            NameValueCollection? headers = CorsPolicy.PreflightHeaders(Surface.CorsOrigins(), state.Origin, gateway.Headers.Get("Access-Control-Request-Headers"), _PreflightMethods, _PreflightHeaders);
            if (headers == null) return Surface.Answer(state, context, 403, null, null);
            return Surface.Answer(state, context, 204, null, headers);
        }

        private static bool Writes(List<OperationScope> scopes)
        {
            foreach (OperationScope s in scopes)
            {
                if (s.OperationType != OperationTypeEnum.Read) return true;
            }

            return false;
        }

        private string? CapMaxResults(NameValueCollection query, string queryString)
        {
            string? raw = query.Get("maxResults");
            int value;
            if (raw == null || !Int32.TryParse(raw, out value) || value <= Surface.Options.MaxListResults) return null;
            StringBuilder sb = new StringBuilder();
            foreach (string? key in query.AllKeys)
            {
                if (key == null) continue;
                string[]? values = query.GetValues(key);
                if (values == null) continue;
                foreach (string v in values)
                {
                    if (sb.Length > 0) sb.Append('&');
                    string sent = String.Equals(key, "maxResults", StringComparison.OrdinalIgnoreCase) ? Surface.Options.MaxListResults.ToString(System.Globalization.CultureInfo.InvariantCulture) : v;
                    sb.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(sent));
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// The path sent to the node, rebuilt from the matched template so the node routes exactly what Warden
        /// classified: literal segments from the template, parameters from the request, and the container replaced by
        /// its backend name.
        /// </summary>
        /// <param name="route">Matched template.</param>
        /// <param name="path">Received path.</param>
        /// <param name="backendName">Backend container name, or null to keep the received segment.</param>
        /// <returns>The path. Never null.</returns>
        public static string CanonicalPath(RouteTemplate route, string path, string? backendName)
        {
            ArgumentNullException.ThrowIfNull(route);
            string template = route.Template.Trim('/');
            if (template.Length == 0) return "/";
            string[] parts = template.Split('/');
            string[] raw = path.Trim('/').Split('/');
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                sb.Append('/');
                string part = parts[i];
                if (part == "{container}") sb.Append(backendName ?? raw[i]);
                else if (part.StartsWith("{", StringComparison.Ordinal)) sb.Append(raw[i]);
                else sb.Append(part);
            }

            return sb.ToString();
        }
    }
}
