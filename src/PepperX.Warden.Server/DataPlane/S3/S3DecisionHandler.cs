namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Security;
    using Switchboard.Core;
    using SyslogLogging;

    /// <summary>
    /// The S3 surface's decision handler and response transform (W9). For every request: classify the operation
    /// (W9.5), authenticate the SigV4 signature (W9.1, W9.2) against the Host it was signed with, turn a virtual-hosted
    /// request (S17: {bucket}.{tenant S3BaseDomain or DataPlane.S3Protocol.BaseDomains}) into the path-style request it
    /// stands for, refuse anonymous requests, resolve
    /// the bucket in the caller's tenant, authorize the operation on it (and <c>Object:Read</c> on the
    /// <c>x-amz-copy-source</c> bucket), then forward with the backend container name in the path and the copy source
    /// (W9.3). <c>ListBuckets</c> is answered here from the namespace (W9.4); <c>CreateBucket</c> and
    /// <c>DeleteBucket</c> go through the namespace's create and delete flows. Responses have backend names rewritten to
    /// frontend names in list and error bodies and in <c>Location</c> (SB-E5), and the node's owner to the tenant
    /// (Q6). Every refusal is an S3 XML error. The
    /// client's signature is forwarded unchanged: PepperX accepts S3 signatures without verifying them, so nothing is
    /// re-signed. A signed streaming upload's chunk and trailer signatures are verified here as the body is forwarded
    /// (S19.3, <see cref="S3ChunkSignatureFilter"/>), and so is the signed payload hash of a body that streams past the
    /// decision hook (<see cref="S3PayloadHashFilter"/>), since the node behind Warden cannot. Thread-safe.
    /// </summary>
    public sealed class S3DecisionHandler
    {
        private const string _Header = "[S3DecisionHandler] ";
        // The S3 preflight rules and header lists are PepperX.Core.S3.S3Cors's, shared with a node's S3.CorsOrigins (S20.3, S21.1).
        private static readonly string _ExposedHeaders = S3Cors.MergeTokens(CorsPolicy.ExposedHeaders, S3Cors.ExposedHeaders);
        private static readonly IReadOnlyCollection<string> _AnyOrigin = new List<string> { "*" };
        private readonly AuthenticationService _Authentication;
        private readonly AuthorizationEvaluator _Authorization;
        private readonly IS3ContainerResolver _Containers;
        private readonly Func<S3Options> _OptionsSource;
        private readonly LoggingModule? _Logging;
        private DataPlaneGate? _Gate = null;
        private Func<IReadOnlyCollection<string>?> _CorsOrigins = () => _AnyOrigin;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="authentication">Authentication service.</param>
        /// <param name="authorization">Authorization evaluator.</param>
        /// <param name="containers">The container namespace as the S3 surface sees it.</param>
        /// <param name="options">S3 options.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public S3DecisionHandler(AuthenticationService authentication, AuthorizationEvaluator authorization, IS3ContainerResolver containers, S3Options options, LoggingModule? logging = null)
            : this(authentication, authorization, containers, Fixed(options ?? throw new ArgumentNullException(nameof(options))), logging)
        {
        }

        /// <summary>
        /// Instantiate with options read on every request (S21.4: <c>DataPlane.S3Protocol</c> changed through the settings
        /// routes applies at once).
        /// </summary>
        /// <param name="authentication">Authentication service.</param>
        /// <param name="authorization">Authorization evaluator.</param>
        /// <param name="containers">The container namespace as the S3 surface sees it.</param>
        /// <param name="options">Returns the current S3 options; never returns null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public S3DecisionHandler(AuthenticationService authentication, AuthorizationEvaluator authorization, IS3ContainerResolver containers, Func<S3Options> options, LoggingModule? logging = null)
        {
            _Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            _Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _OptionsSource = options ?? throw new ArgumentNullException(nameof(options));
            _Logging = logging;
        }

        private S3Options _Options
        {
            get
            {
                return _OptionsSource() ?? throw new InvalidOperationException("The S3 options source returned null.");
            }
        }

        /// <summary>
        /// Audit service for the container events of <c>CreateBucket</c> and <c>DeleteBucket</c> (the same events as the
        /// REST container routes), or null for none.
        /// </summary>
        public AuditService? Audit { get; set; } = null;

        /// <summary>
        /// The allowed CORS origins (the management port's <c>Management.CorsOrigins</c>), read on every answer and
        /// preflight, and on every forwarded response, whose own CORS headers are replaced. Defaults to any origin
        /// (<c>*</c>). Never null.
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

        /// <summary>
        /// Register the decision handler and the response transform under <see cref="DataPlaneIds.S3Handler"/>.
        /// </summary>
        /// <param name="gate">Gate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="gate"/> is null.</exception>
        public void Register(DataPlaneGate gate)
        {
            ArgumentNullException.ThrowIfNull(gate);
            _Gate = gate;
            gate.Register(DataPlaneIds.S3Handler, DecideAsync);
            gate.RegisterTransform(DataPlaneIds.S3Handler, TransformAsync);
            gate.RegisterRequestBodyFilter(DataPlaneIds.S3Handler, S3RequestBodyFilter.Create);
        }

        /// <summary>
        /// Decide one S3 request.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="gateway"/> is null.</exception>
        public async Task<GatewayDecision> DecideAsync(GatewayDecisionContext gateway, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            RequestContext context = GatewayRequestBuilder.Context(gateway, ProtocolEnum.S3);
            S3RequestState state = new S3RequestState();
            state.FrontendPath = gateway.Path;
            state.Context = context;
            state.Origin = gateway.Headers.Get("Origin");
            state.PublicOrigin = PublicOriginOf(gateway);
            bool head = String.Equals(gateway.Method, "HEAD", StringComparison.OrdinalIgnoreCase);
            if (IsPreflight(gateway)) return Preflight(gateway, context, state);
            GatewayDecision decision;

            try
            {
                decision = await DecideCoreAsync(gateway, context, state, head, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "request " + context.RequestId + " failed: " + ex.GetType().Name + ": " + ex.Message);
                decision = Error(500, S3ErrorCodes.InternalError, "We encountered an internal error. Please try again.", gateway.Path, context, state, head, null);
            }

            if (decision.Kind == GatewayDecisionKindEnum.Respond)
            {
                NameValueCollection headers = decision.ResponseHeaders ?? new NameValueCollection();
                if (CorsPolicy.Apply(headers, _CorsOrigins(), state.Origin, _ExposedHeaders)) decision.ResponseHeaders = headers;
            }

            return decision;
        }

        /// <summary>
        /// Transform one S3 response: finish a pending create or delete, replace the node's CORS headers with Warden's
        /// policy, and rewrite backend names to frontend names in <c>Location</c> and in list and error bodies.
        /// </summary>
        /// <param name="response">Response context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="response"/> is null.</exception>
        public async Task TransformAsync(GatewayResponseContext response, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(response);
            S3RequestState? state = response.State as S3RequestState;
            if (state == null) return;
            RecordOutcomes(response, state);
            CorsPolicy.ReplaceForwarded(response.Headers, _CorsOrigins(), state.Origin, ExposedWithUserMetadata(response.Headers));
            bool succeeded = response.OriginStatusCode >= 200 && response.OriginStatusCode < 300;
            if (state.Bucket != null && (state.PendingCreate || state.PendingDelete))
            {
                try
                {
                    if (state.PendingCreate) await _Containers.CompleteCreateAsync(state.Bucket, succeeded, token).ConfigureAwait(false);
                    else await _Containers.CompleteDeleteAsync(state.Bucket, succeeded, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "finishing " + state.Operation + " failed; the reconciler will settle it: " + ex.Message);
                }

                await AuditBucketAsync(state, state.Bucket, response.OriginStatusCode, succeeded, token).ConfigureAwait(false);
            }

            if (state.VersionDelete && succeeded && state.Bucket != null) await AuditVersionDeleteAsync(state, state.Bucket, response.OriginStatusCode, token).ConfigureAwait(false);

            if (state.Names.Count == 0) return;
            string? virtualBackend = state.VirtualHosted ? state.Bucket?.BackendName : null;
            Stopwatch watch = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteOut))
            {
                try
                {
                    string? location = response.Headers.Get("Location");
                    if (location != null)
                    {
                        string rewritten;
                        if (state.Operation == "PostObject" && response.StatusCode == 303)
                        {
                            // S20: success_action_redirect is the page's own URL; only its bucket parameter names the bucket.
                            rewritten = S3ResponseRewriter.RewriteRedirectBucket(location, state.Names);
                        }
                        else if (state.Operation == "PostObject")
                        {
                            rewritten = S3ResponseRewriter.ReplaceOrigin(S3ResponseRewriter.RewritePath(location, state.Names, virtualBackend), state.PublicOrigin);
                        }
                        else
                        {
                            rewritten = S3ResponseRewriter.RewritePath(location, state.Names, virtualBackend);
                        }

                        if (!ReferenceEquals(rewritten, location)) response.Headers.Set("Location", rewritten);
                    }

                    bool error = response.StatusCode >= 300;
                    if (response.Mode == GatewayResponseModeEnum.Buffered && response.Body != null && response.Body.Length > 0 && (state.RewritesBody || error))
                    {
                        string? text = response.GetBodyText();
                        string replaced = S3ResponseRewriter.RewriteXml(text, state.Names, virtualBackend, state.PublicOrigin);

                        // Q6: the owner is the tenant, not the node's "pepperx".
                        if (state.RewritesBody && !error && !String.IsNullOrEmpty(state.TenantId))
                        {
                            replaced = S3OwnerRewriter.Rewrite(replaced, state.TenantId, state.OwnerName ?? state.TenantId);
                        }

                        if (!String.Equals(replaced, text, StringComparison.Ordinal)) response.ReplaceBodyText(replaced, response.ContentType);
                    }
                }
                catch (Exception)
                {
                    WardenTelemetry.RecordRewriteError(ProtocolEnum.S3);
                    throw;
                }
            }

            WardenTelemetry.RecordStage(ProtocolEnum.S3, RequestStageEnum.Rewrite, watch.Elapsed.TotalSeconds);
        }

        /// <summary>
        /// S25: the outcome counters for a forwarded answer, with the error code read from a buffered error body.
        /// </summary>
        private static void RecordOutcomes(GatewayResponseContext response, S3RequestState state)
        {
            if (state.Outcomes == null) return;
            try
            {
                string? errorCode = null;
                if (response.StatusCode >= 400 && response.Mode == GatewayResponseModeEnum.Buffered && response.Body != null && response.Body.Length > 0)
                {
                    errorCode = S3TelemetryLabels.ErrorCodeOf(response.GetBodyText());
                }

                state.Outcomes.RecordForwarded(response.StatusCode, errorCode);
            }
            catch (Exception)
            {
                // Telemetry never fails a response.
            }
        }

        private async Task<GatewayDecision> DecideCoreAsync(GatewayDecisionContext gateway, RequestContext context, S3RequestState state, bool head, CancellationToken token)
        {
            string resource = gateway.Path;
            AuthenticationRequest authRequest = GatewayRequestBuilder.Authentication(gateway, ProtocolEnum.S3);

            // x-amz-* headers a presigner put in the URL become headers here, after the headers the signature is checked
            // over were copied and before anything is classified, refused, or rewritten by them.
            List<string> presignedHeaders = S3PresignedHeaders.Apply(gateway.QueryString, gateway.Headers, out string? invalidHeader);
            S3ClassifiedRequest classified = Classify(gateway, gateway.Path, state);
            if (invalidHeader != null)
                return Error(400, S3ErrorCodes.InvalidArgument, "A query parameter of a presigned URL has a value that is not a valid header value.", resource, context, state, head, null);

            SigV4Request signed = new SigV4Request();
            signed.Method = gateway.Method.ToUpperInvariant();
            signed.RawPath = gateway.Path;
            signed.RawQuery = gateway.QueryString;
            signed.Headers = authRequest.Headers;

            // An edge on Switchboard before 7.2.2 drops the Content-Type of a body-less request; it forwards the value in
            // X-Forwarded-Content-Type so the signature still checks.
            S3ForwardedContentType.Restore(signed.Headers, gateway.PeerTrusted, gateway.ContentLength);

            // The AWS Common Runtime signs Content-Length: 0 on a body-less GET; Switchboard (the edge) does not forward a
            // Content-Length for a request without a body, so the signed value is put back.
            S3BodylessContentLength.Restore(signed.Headers, gateway.BodyState == GatewayBodyStateEnum.None && gateway.ContentLength <= 0);

            // S20: a browser form upload is authenticated from its form fields (the policy signature), not a header.
            S3PostForm? postForm = null;
            if (IsFormPost(gateway))
            {
                GatewayDecision? unreadable = ReadPostForm(gateway, context, state, resource, out postForm);
                if (unreadable != null) return unreadable;
            }

            AuthenticationOutcome authenticated;
            Stopwatch watch = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Authenticate))
            {
                if (postForm != null) authenticated = await _Authentication.AuthenticateS3PostAsync(postForm.Fields, authRequest, _Options, context, token).ConfigureAwait(false);
                else authenticated = await _Authentication.AuthenticateS3Async(signed, authRequest, _Options, context, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.S3, RequestStageEnum.Authenticate, watch.Elapsed.TotalSeconds);
            Fill(state, context);
            if (!authenticated.Continue)
            {
                return Error(authenticated.StatusCode, authenticated.ErrorCode ?? S3ErrorCodes.AccessDenied, authenticated.Message ?? "Authentication failed.", resource, context, state, head, authenticated.RetryAfterSeconds);
            }

            // S17: a virtual-hosted request ({bucket}.{base domain}, the tenant's own S3BaseDomain or a shared
            // DataPlane.S3Protocol.BaseDomains entry) was verified above against the Host it was signed with; from here on
            // it is the path-style request it stands for, and it is forwarded path-style with the backend name.
            string? virtualBucket = VirtualBucket(authRequest.Host, context.Authentication.Tenant);
            if (virtualBucket != null)
            {
                state.VirtualHosted = true;
                string path = String.IsNullOrEmpty(gateway.Path) || gateway.Path == "/" ? String.Empty : gateway.Path;
                classified = Classify(gateway, "/" + virtualBucket + path, state);
            }

            if (classified.VersionId != null && String.Equals(classified.Scope.RequestType, OperationScopeMap.VersionDeleteRequestType, StringComparison.Ordinal))
            {
                VersionDeleteAudit.Add(context, classified.VersionId);
            }

            if (!context.IsAuthenticated)
            {
                await _Authorization.AuthorizeAsync(context, classified.Scope, null, token).ConfigureAwait(false);
                return Error(403, S3ErrorCodes.AccessDenied, "Anonymous requests are not accepted; sign requests with AWS Signature Version 4.", resource, context, state, head, null);
            }

            if (classified.Operation == null && classified.Unsupported)
            {
                // An operation PepperX's S3 server does not implement: the same 501 the node would give (UT-13), audited,
                // never forwarded.
                _Authorization.AuditSink?.NotFound(context, classified.Scope, "PepperX does not implement the S3 operation " + gateway.Method.ToUpperInvariant() + " " + Shown(resource), 501);
                return Error(501, S3ErrorCodes.NotImplemented, "PepperX does not implement this S3 operation.", resource, context, state, head, null);
            }

            if (classified.Operation == null)
            {
                await _Authorization.AuthorizeAsync(context, classified.Scope, null, token).ConfigureAwait(false);
                return Error(403, S3ErrorCodes.AccessDenied, "This operation is not available through Warden.", resource, context, state, head, null);
            }

            if (classified.Operation == "PostObject" && !_Options.PostObjectEnabled)
            {
                // S21.4: browser form uploads are turned off on this endpoint; refused and audited, never forwarded.
                AuditRefusal(context, classified, "Refused S3 POST upload: DataPlane.S3Protocol.PostObjectEnabled is false", 403);
                return Error(403, S3ErrorCodes.AccessDenied, "Browser-based POST uploads are turned off on this endpoint.", resource, context, state, head, null);
            }

            // S19.3: a signed streaming upload has every chunk and trailer signature checked as Warden forwards it. One
            // without a header signature (presigned) has no chain to check and is refused, as on a node.
            SigV4ChunkVerifier? chunkVerifier = null;
            if (postForm == null && _Options.VerifyChunkSignatures && IsSignedStreaming(gateway))
            {
                chunkVerifier = authenticated.ChunkVerifier;
                if (chunkVerifier == null && !IsHeaderSigned(gateway))
                {
                    WardenTelemetry.RecordS3ChunkSignature(classified.Operation, S3TelemetryLabels.SignatureFailed);
                    AuditRefusal(context, classified, "Refused S3 signed streaming upload: no Authorization header signature to chain its chunk signatures from", 403);
                    return Error(403, S3ErrorCodes.SignatureDoesNotMatch, "A signed streaming upload (x-amz-content-sha256: " + gateway.Headers.Get(S3PayloadMode.ContentSha256Header) + ") must be signed with AWS4-HMAC-SHA256 in the Authorization header.", resource, context, state, head, null);
                }
            }

            string tenantId = context.TenantId ?? String.Empty;
            GatewayDecision? refused = RefuseHeaders(gateway, context, classified, state, head, resource, tenantId);
            if (refused != null) return refused;

            if (classified.Operation == "ListBuckets") return await ListBucketsAsync(context, classified, state, SigV4.QueryValues(gateway.QueryString), token).ConfigureAwait(false);
            if (classified.Operation == "CreateBucket")
            {
                GatewayDecision created = await CreateBucketAsync(gateway, context, classified, state, head, resource, token).ConfigureAwait(false);
                return WithBodyCheck(gateway, created, chunkVerifier, context, classified, state, resource);
            }

            // SB-6: Switchboard 7.2 can forward dot segments literally (ApiEndpoint.PreservePathDotSegments), but Warden keeps
            // refusing them. Tenant isolation rests on the first path segment being the tenant's backend bucket, and
            // whether "/wx-a/x/../../wx-b/k" stays inside wx-a then depends on the node's HTTP and S3 parsers never
            // resolving dot segments, which Warden cannot enforce or observe. The S3 endpoint does not set the flag, so
            // Switchboard still resolves dot segments outbound; refusing them here keeps the key the caller signed and
            // the key the node sees the same.
            if (HasDotSegment(classified.RawRemainder))
            {
                return Error(400, S3ErrorCodes.InvalidArgument, "Keys with '.' or '..' path segments cannot be addressed through Warden.", resource, context, state, head, null);
            }

            S3BucketMapping? bucket = await _Containers.ResolveAsync(tenantId, classified.Bucket!, token).ConfigureAwait(false);
            if (bucket == null) return await MissingBucketAsync(context, classified.Scope, resource, state, head, token).ConfigureAwait(false);
            state.Bucket = bucket;
            state.Touch(bucket);

            S3BucketMapping? source = null;
            if (classified.CopySource != null)
            {
                OperationScope read = OperationScopeMap.ClassifyS3("GetObject");
                source = await _Containers.ResolveAsync(tenantId, classified.CopySource.Bucket, token).ConfigureAwait(false);
                if (source == null) return await MissingBucketAsync(context, read, "/" + classified.CopySource.Bucket, state, head, token).ConfigureAwait(false);
                AuthorizationDecision readable = await AuthorizeAsync(context, read, source.ContainerId, token).ConfigureAwait(false);
                if (!readable.IsPermitted) return Denied(resource, context, state, head);
                state.Touch(source);
            }

            AuthorizationDecision decision = await AuthorizeAsync(context, classified.Scope, bucket.ContainerId, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(resource, context, state, head);
            state.VersionDelete = classified.Scope.ResourceType == ResourceTypeEnum.ObjectVersion;

            if (classified.Operation == "DeleteObjects")
            {
                GatewayDecision? refusal = await AuthorizeDeleteObjectsAsync(gateway, context, state, bucket, resource, token).ConfigureAwait(false);
                if (refusal != null) return refusal;
            }

            if (classified.Operation == "PostObject" && postForm != null)
            {
                GatewayDecision? refusal = CheckPostForm(postForm, context, classified, state, resource, tenantId);
                if (refusal != null) return refusal;
            }

            // Before the bucket is marked for deletion: a refusal after that would leave it so.
            if (!await TakeSlotAsync(gateway, context, token).ConfigureAwait(false)) return OverShare(resource, context, state, head);
            if (classified.Operation == "DeleteBucket")
            {
                if (!await _Containers.BeginDeleteAsync(bucket, token).ConfigureAwait(false))
                {
                    return Error(409, S3ErrorCodes.OperationAborted, "A conflicting conditional operation is currently in progress against this resource. Please try again.", resource, context, state, head, null);
                }

                state.PendingDelete = true;
            }

            GatewayDecision forward = Forward(context, classified, bucket, source, state);
            foreach (string name in presignedHeaders)
            {
                // Forward set the copy source with the backend bucket name; StripExpectedOwner removes the owner headers.
                if (String.Equals(name, "x-amz-copy-source", StringComparison.OrdinalIgnoreCase)
                    || String.Equals(name, S3HeaderPolicy.ExpectedBucketOwnerHeader, StringComparison.OrdinalIgnoreCase)
                    || String.Equals(name, S3HeaderPolicy.SourceExpectedBucketOwnerHeader, StringComparison.OrdinalIgnoreCase)) continue;
                forward.SetHeader(name, gateway.Headers.Get(name) ?? String.Empty);
            }

            // The node must never read one of these from the query: a copy source there names the client's bucket, not the
            // backend bucket Warden authorized.
            string? query = S3PresignedHeaders.Strip(gateway.QueryString);
            if (query != null) forward.RewriteQuery = query;
            StripExpectedOwner(gateway, forward);

            // S20: the node skips its own policy evaluation (which would see the backend bucket name) only for a form
            // Warden verified, and only with S3.BehindWarden, from a peer in its S3.TrustedProxies; a client's own header never passes.
            if (gateway.Headers.Get(S3PostForm.PolicyVerifiedHeader) != null) forward.RemoveHeader(S3PostForm.PolicyVerifiedHeader);
            if (classified.Operation == "PostObject" && postForm != null) forward.SetHeader(S3PostForm.PolicyVerifiedHeader, "true");
            return WithBodyCheck(gateway, forward, chunkVerifier, context, classified, state, resource);
        }

        /// <summary>
        /// S19.3: whether the request's payload mode carries chunk signatures (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>
        /// or <c>-TRAILER</c>). <c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c> has none and is forwarded unfiltered; its
        /// trailer checksum is the node's to check.
        /// </summary>
        private static bool IsSignedStreaming(GatewayDecisionContext gateway)
        {
            S3PayloadModeEnum mode = S3PayloadMode.Parse(gateway.Headers.Get(S3PayloadMode.ContentSha256Header));
            return mode == S3PayloadModeEnum.StreamingSigned || mode == S3PayloadModeEnum.StreamingSignedTrailer;
        }

        private static bool IsHeaderSigned(GatewayDecisionContext gateway)
        {
            string? authorization = gateway.Headers.Get("Authorization");
            return authorization != null && authorization.TrimStart().StartsWith(SigV4.Algorithm, StringComparison.Ordinal);
        }

        /// <summary>
        /// Ask Switchboard to run a request body filter (<c>Inspect</c>: the node gets the client's bytes unchanged, each
        /// only once it checked) over a forwarded body Warden must verify: <see cref="S3ChunkSignatureFilter"/> for a signed
        /// streaming upload (S19.3), or <see cref="S3PayloadHashFilter"/> for a body whose payload hash is signed
        /// (<c>x-amz-content-sha256</c> a hex SHA-256) and that streams past the decision hook, so authentication could not
        /// hash it (a buffered body was hashed there). A refusal from the filter is answered like Warden's own S3 errors
        /// (the XML error, <c>x-amz-request-id</c>, CORS), counted, and a signature failure audited. Decisions that do not
        /// forward, and requests that need neither check, are returned unchanged.
        /// </summary>
        private GatewayDecision WithBodyCheck(GatewayDecisionContext gateway, GatewayDecision decision, SigV4ChunkVerifier? verifier, RequestContext context, S3ClassifiedRequest classified, S3RequestState state, string resource)
        {
            if (decision.Kind != GatewayDecisionKindEnum.Continue) return decision;
            string? payloadHash = gateway.Headers.Get(S3PayloadMode.ContentSha256Header);
            bool streamedHash = verifier == null
                && SigV4.IsHexSha256(payloadHash)
                && gateway.BodyState != GatewayBodyStateEnum.None
                && gateway.BodyState != GatewayBodyStateEnum.Buffered;
            if (verifier == null && !streamedHash) return decision;

            string? operation = classified.Operation;
            Func<int, string, string, GatewayRequestBodyRejectedException> reject = (status, code, message) =>
            {
                Fill(state, context);
                WardenTelemetry.RecordRequest(ProtocolEnum.S3, WardenTelemetry.OutcomeOf(status));
                state.Outcomes?.RecordAnswer(status);
                if (status == 403) AuditRefusal(context, classified, "Refused S3 upload: " + message, status);
                _Logging?.Warn(_Header + "request " + context.RequestId + " body refused with " + status + " " + code + ": " + message);
                NameValueCollection headers = RequestIdHeaders(context, status == 503 ? 1 : null);
                CorsPolicy.Apply(headers, _CorsOrigins(), state.Origin, _ExposedHeaders);
                byte[] body = Encoding.UTF8.GetBytes(S3Xml.Error(code, message, resource, context.RequestId));
                return new GatewayRequestBodyRejectedException(status, S3Xml.ContentType, body, headers);
            };

            if (verifier != null)
            {
                state.ChunkSignatures = new S3ChunkSignatureCheck(
                    verifier,
                    reject,
                    () => WardenTelemetry.RecordS3ChunkSignature(operation, S3TelemetryLabels.SignatureVerified),
                    () => WardenTelemetry.RecordS3ChunkSignature(operation, S3TelemetryLabels.SignatureFailed));
            }
            else
            {
                state.PayloadHash = new S3PayloadHashCheck(payloadHash!, reject, null, null);
            }

            decision.RequestBodyFilterMode = GatewayRequestBodyFilterModeEnum.Inspect;
            return decision;
        }

        /// <summary>
        /// S20: whether a request is a browser form upload: a <c>POST</c> with a <c>multipart/form-data</c> body and no
        /// query string (path-style <c>POST /{bucket}</c>, or <c>POST /</c> on a virtual-hosted bucket).
        /// </summary>
        private static bool IsFormPost(GatewayDecisionContext gateway)
        {
            return String.Equals(gateway.Method, "POST", StringComparison.OrdinalIgnoreCase)
                && String.IsNullOrEmpty(gateway.QueryString)
                && S3PostForm.IsForm(gateway.Headers.Get("Content-Type"));
        }

        /// <summary>
        /// S20: parse a form upload's buffered body (Switchboard buffers <c>POST /</c> and <c>POST /{bucket}</c> up to
        /// <c>DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes</c>, <see cref="S3BodyRoutes"/>). A form over that limit
        /// cannot have its policy checked, so it is refused with <c>400 EntityTooLarge</c>. Returns the refusal, or null
        /// with the form.
        /// </summary>
        private GatewayDecision? ReadPostForm(GatewayDecisionContext gateway, RequestContext context, S3RequestState state, string resource, out S3PostForm? form)
        {
            form = null;
            switch (gateway.BodyState)
            {
                case GatewayBodyStateEnum.Buffered:
                    break;
                case GatewayBodyStateEnum.OverBudget:
                    return Error(503, S3ErrorCodes.SlowDown, "Please reduce your request rate.", resource, context, state, false, 1);
                case GatewayBodyStateEnum.TooLarge:
                    return Error(400, S3ErrorCodes.EntityTooLarge, "Your proposed upload exceeds the maximum allowed size: a POST upload through Warden may be at most " + _Options.DeleteObjectsBodyLimitBytes.ToString(CultureInfo.InvariantCulture) + " bytes (DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes); use PutObject or a multipart upload for larger objects.", resource, context, state, false, null);
                default:
                    return Error(400, S3ErrorCodes.MalformedPOSTRequest, "The body of your POST request is not well-formed multipart/form-data.", resource, context, state, false, null);
            }

            try
            {
                form = S3PostForm.Parse(gateway.Body, gateway.Headers.Get("Content-Type"));
                return null;
            }
            catch (S3PostException ex)
            {
                return Error(ex.StatusCode, ex.Code, ex.Message, resource, context, state, false, null);
            }
        }

        /// <summary>
        /// S20: a verified form's policy, evaluated against the bucket name the client used (the node would see the
        /// backend name), its file size against <c>content-length-range</c>, and its fields against the header rules of
        /// <c>PutObject</c> (<see cref="S3HeaderPolicy"/>, the expected bucket owner being the tenant GUID). Refusals are
        /// audited. Returns the refusal, or null.
        /// </summary>
        private GatewayDecision? CheckPostForm(S3PostForm form, RequestContext context, S3ClassifiedRequest classified, S3RequestState state, string resource, string tenantId)
        {
            try
            {
                string? policy = form.Fields["policy"];
                if (!String.IsNullOrEmpty(policy))
                {
                    // Amazon S3 evaluates the policy after ${filename} is replaced (S01.4 probe POST-1).
                    S3PostPolicy parsed = S3PostPolicy.Parse(policy);
                    parsed.Evaluate(S3PostForm.Substituted(form.Fields, form.FileName), classified.Bucket ?? String.Empty, DateTime.UtcNow);
                    parsed.CheckLength(form.FileLength, true);
                }
            }
            catch (S3PostException ex)
            {
                AuditRefusal(context, classified, "Refused S3 POST upload: " + ex.Message, ex.StatusCode);
                return Error(ex.StatusCode, ex.Code, ex.Message, resource, context, state, false, null, ex.Elements);
            }

            S3HeaderRefusal? refusal = S3HeaderPolicy.Evaluate("PostObject", name => form.Fields[name], true, tenantId);
            if (refusal == null) return null;
            state.Outcomes?.RecordRefusedHeader(refusal.Header);
            AuditRefusal(context, classified, "Refused S3 POST upload field " + refusal.Header + ": " + refusal.Message, refusal.StatusCode);
            return Error(refusal.StatusCode, refusal.Code, refusal.Message, resource, context, state, false, null);
        }

        private void AuditRefusal(RequestContext context, S3ClassifiedRequest classified, string description, int status)
        {
            try
            {
                _Authorization.AuditSink?.NotFound(context, classified.Scope, description, status);
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "audit sink failed: " + ex.Message);
            }
        }

        /// <summary>
        /// S15: the request headers PepperX cannot honor are refused here, before anything is forwarded, from the table the
        /// node uses (<see cref="S3HeaderPolicy"/>), and audited. <c>x-amz-server-side-encryption: AES256</c> is left to the
        /// node, which accepts it only with <c>S3.AttestEncryptionAtRest</c>. The expected bucket owner is the tenant GUID,
        /// the owner ID Warden reports (Q6).
        /// </summary>
        private GatewayDecision? RefuseHeaders(GatewayDecisionContext gateway, RequestContext context, S3ClassifiedRequest classified, S3RequestState state, bool head, string resource, string tenantId)
        {
            S3HeaderRefusal? refusal = S3HeaderPolicy.Evaluate(classified.Operation, name => gateway.Headers.Get(name), true, tenantId);
            if (refusal == null) return null;
            state.Outcomes?.RecordRefusedHeader(refusal.Header);
            try
            {
                _Authorization.AuditSink?.NotFound(context, classified.Scope, "Refused S3 request header " + refusal.Header + ": " + refusal.Message, refusal.StatusCode);
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "audit sink failed: " + ex.Message);
            }

            return Error(refusal.StatusCode, refusal.Code, refusal.Message, resource, context, state, head, null);
        }

        /// <summary>
        /// The expected bucket owner headers were checked against the tenant GUID; the node behind Warden reports its own
        /// owner ID and would refuse them, so they are not forwarded. The node does not verify the forwarded signature.
        /// </summary>
        private static void StripExpectedOwner(GatewayDecisionContext gateway, GatewayDecision decision)
        {
            if (gateway.Headers.Get(S3HeaderPolicy.ExpectedBucketOwnerHeader) != null) decision.RemoveHeader(S3HeaderPolicy.ExpectedBucketOwnerHeader);
            if (gateway.Headers.Get(S3HeaderPolicy.SourceExpectedBucketOwnerHeader) != null) decision.RemoveHeader(S3HeaderPolicy.SourceExpectedBucketOwnerHeader);
        }

        private async Task<GatewayDecision?> AuthorizeDeleteObjectsAsync(GatewayDecisionContext gateway, RequestContext context, S3RequestState state, S3BucketMapping bucket, string resource, CancellationToken token)
        {
            // An entry with a VersionId is a permanent delete (D3): ObjectVersion:Delete in addition to Object:Delete. A
            // body Warden cannot see (larger than DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes, or not buffered) is
            // treated as naming one.
            bool versioned;
            List<string> versionIds = new List<string>();
            switch (gateway.BodyState)
            {
                case GatewayBodyStateEnum.None:
                    versioned = false;
                    break;
                case GatewayBodyStateEnum.Buffered:
                    bool chunked = S3DeleteObjectsBody.IsAwsChunked(gateway.Headers.Get("Content-Encoding"), gateway.Headers.Get("x-amz-content-sha256"));
                    versioned = S3DeleteObjectsBody.NamesVersion(gateway.Body, chunked, versionIds, VersionDeleteAudit.MaxVersionIds);
                    break;
                case GatewayBodyStateEnum.OverBudget:
                    return Error(503, S3ErrorCodes.SlowDown, "Please reduce your request rate.", resource, context, state, false, 1);
                default:
                    versioned = true;
                    break;
            }

            if (!versioned) return null;
            foreach (string id in versionIds) VersionDeleteAudit.Add(context, id);
            AuthorizationDecision permanent = await AuthorizeAsync(context, OperationScopeMap.S3VersionDelete, bucket.ContainerId, token).ConfigureAwait(false);
            if (!permanent.IsPermitted) return Denied(resource, context, state, false);
            state.VersionDelete = true;
            return null;
        }

        private async Task AuditVersionDeleteAsync(S3RequestState state, S3BucketMapping bucket, int status, CancellationToken token)
        {
            AuditService? audit = Audit;
            if (audit == null || state.Context == null) return;
            try
            {
                await audit.RecordAsync(VersionDeleteAudit.Record(state.Context, bucket.TenantId, bucket.ContainerId, status), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "auditing " + state.Operation + " failed: " + ex.Message);
            }
        }

        private async Task AuditBucketAsync(S3RequestState state, S3BucketMapping bucket, int status, bool succeeded, CancellationToken token)
        {
            AuditService? audit = Audit;
            if (audit == null || state.Context == null) return;
            AuditEventTypeEnum eventType;
            string description;
            if (state.PendingCreate)
            {
                eventType = succeeded ? AuditEventTypeEnum.ContainerProvisioned : AuditEventTypeEnum.ContainerProvisionFailed;
                description = succeeded ? "container " + bucket.Name + " created" : "container " + bucket.Name + " not created: the node answered " + status;
            }
            else
            {
                if (!succeeded) return;
                eventType = AuditEventTypeEnum.ContainerDeleted;
                description = "container " + bucket.Name + " deleted";
            }

            try
            {
                AuditRecord record = AuditRecordFactory.FromContext(eventType, state.Context);
                record.TenantId = bucket.TenantId;
                record.ResourceId = bucket.ContainerId;
                record.ResourceType = EnumText.Of(ResourceTypeEnum.Container);
                record.StatusCode = status;
                record.StatusDescription = description;
                await audit.RecordAsync(record, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "auditing " + state.Operation + " failed: " + ex.Message);
            }
        }

        private async Task<GatewayDecision> ListBucketsAsync(RequestContext context, S3ClassifiedRequest classified, S3RequestState state, Dictionary<string, string> query, CancellationToken token)
        {
            AuthorizationDecision decision = await AuthorizeAsync(context, classified.Scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied("/", context, state, false);
            string tenantId = context.TenantId ?? String.Empty;

            // S04: max-buckets, continuation-token (opaque, bound to the tenant), prefix, and bucket-region, as on a node.
            // A bucket-region that is not one of this endpoint's regions is refused as Amazon S3 refuses it (S01.4).
            query.TryGetValue(S3BucketListing.BucketRegionArgument, out string? regionFilter);
            string? regionError = S3BucketListing.CheckBucketRegion(regionFilter, _Options.Regions);
            if (regionError != null) return InvalidArgument(regionError, S3BucketListing.BucketRegionArgument, regionFilter, context, state);
            query.TryGetValue(S3BucketListing.MaxBucketsArgument, out string? rawMax);
            string? maxError = S3BucketListing.ParseMaxBuckets(rawMax, out int? maxBuckets);
            if (maxError != null) return InvalidArgument(maxError, S3BucketListing.MaxBucketsArgument, rawMax, context, state);
            string? after = null;
            if (query.TryGetValue(S3BucketListing.ContinuationTokenArgument, out string? sentToken))
            {
                if (!S3BucketListing.TryDecodeToken(sentToken, tenantId, out string resume))
                {
                    // S21.5: a token Warden did not issue to this tenant (another tenant's, or forged) is audited like
                    // any other cross-tenant attempt.
                    AuditRefusal(context, classified, "Refused S3 ListBuckets continuation token: not issued to the caller's tenant", 400);
                    return InvalidArgument(S3BucketListing.InvalidTokenMessage, S3BucketListing.ContinuationTokenArgument, sentToken, context, state);
                }

                after = resume;
            }

            query.TryGetValue(S3BucketListing.PrefixArgument, out string? prefix);
            if (String.IsNullOrEmpty(prefix)) prefix = null;
            string region = _Options.Regions[0];

            // BucketRegion only when the request carries a ListBuckets argument, as Amazon S3 answers (S01.4).
            bool withRegion = S3BucketListing.IsParameterized(prefix, rawMax, sentToken, regionFilter);

            List<S3BucketMapping> buckets = new List<S3BucketMapping>();
            if (S3BucketListing.RegionMatches(regionFilter, region))
            {
                foreach (S3BucketMapping bucket in await _Containers.ListAsync(tenantId, token).ConfigureAwait(false))
                {
                    if (prefix != null && !bucket.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    if (after != null && String.CompareOrdinal(bucket.Name, after) <= 0) continue;
                    buckets.Add(bucket);
                }
            }

            List<S3BucketMapping> visible = buckets;
            PepperX.Warden.Core.Security.AuthenticationContext auth = context.Authentication;
            if (decision.Bypass == null && auth.PrincipalType != null && !String.IsNullOrEmpty(auth.PrincipalId))
            {
                EffectivePermissionSet set = await _Authorization.Resolver.ResolveAsync(tenantId, auth.PrincipalType.Value, auth.PrincipalId!, token).ConfigureAwait(false);
                List<string> ids = new List<string>();
                foreach (S3BucketMapping bucket in buckets) ids.Add(bucket.ContainerId);
                HashSet<string> permitted = new HashSet<string>(PermissionEvaluator.Filter(set, ResourceTypeEnum.Container, OperationTypeEnum.Read, ids, false), StringComparer.Ordinal);
                visible = new List<S3BucketMapping>();
                foreach (S3BucketMapping bucket in buckets)
                {
                    if (permitted.Contains(bucket.ContainerId)) visible.Add(bucket);
                }
            }

            // The page is taken from the buckets the caller may read (in name order, from ListAsync), so its token
            // resumes after the last one the caller saw.
            string? next = null;
            if (maxBuckets != null && visible.Count > maxBuckets.Value)
            {
                visible = visible.GetRange(0, maxBuckets.Value);
                next = S3BucketListing.EncodeToken(tenantId, visible[visible.Count - 1].Name);
            }

            Tenant? tenant = auth.Tenant;
            string xml = S3Xml.ListBuckets(tenantId, tenant?.Name ?? tenantId, visible, withRegion ? region : null, prefix, next);
            WardenTelemetry.RecordRequest(ProtocolEnum.S3, RequestOutcomeEnum.Success);
            state.Outcomes?.RecordAnswer(200);
            GatewayDecision answer = GatewayDecision.Respond(200, S3Xml.ContentType, Encoding.UTF8.GetBytes(xml), RequestIdHeaders(context, null));
            answer.State = state;
            return answer;
        }

        private static GatewayDecision InvalidArgument(string message, string argumentName, string? argumentValue, RequestContext context, S3RequestState state)
        {
            Fill(state, context);
            WardenTelemetry.RecordRequest(ProtocolEnum.S3, WardenTelemetry.OutcomeOf(400));
            state.Outcomes?.RecordAnswer(400);
            byte[] body = Encoding.UTF8.GetBytes(S3Xml.Error(S3ErrorCodes.InvalidArgument, message, null, context.RequestId, argumentName, argumentValue));
            GatewayDecision decision = GatewayDecision.Respond(400, S3Xml.ContentType, body, RequestIdHeaders(context, null));
            decision.State = state;
            return decision;
        }

        private async Task<GatewayDecision> CreateBucketAsync(GatewayDecisionContext gateway, RequestContext context, S3ClassifiedRequest classified, S3RequestState state, bool head, string resource, CancellationToken token)
        {
            AuthorizationDecision decision = await AuthorizeAsync(context, classified.Scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(resource, context, state, head);
            string name = classified.Bucket!;
            if (!S3RequestClassifier.IsValidBucketName(name))
            {
                return Error(400, S3ErrorCodes.InvalidBucketName, "The specified bucket is not valid.", resource, context, state, head, null);
            }

            // Before the name is reserved: a refusal after that would leave it so.
            if (!await TakeSlotAsync(gateway, context, token).ConfigureAwait(false)) return OverShare(resource, context, state, head);
            S3BucketMapping? reserved;
            try
            {
                reserved = await _Containers.BeginCreateAsync(context.TenantId ?? String.Empty, name, token).ConfigureAwait(false);
            }
            catch (ArgumentException)
            {
                return Error(400, S3ErrorCodes.InvalidBucketName, "The specified bucket is not valid.", resource, context, state, head, null);
            }

            if (reserved == null)
            {
                return Error(409, S3ErrorCodes.BucketAlreadyOwnedByYou, "Your previous request to create the named bucket succeeded and you already own it.", resource, context, state, head, null);
            }

            state.Bucket = reserved;
            state.PendingCreate = true;
            state.Touch(reserved);
            return Forward(context, classified, reserved, null, state);
        }

        private async Task<bool> TakeSlotAsync(GatewayDecisionContext gateway, RequestContext context, CancellationToken token)
        {
            return _Gate == null || await _Gate.TakeSlotAsync(gateway, context.TenantId ?? String.Empty, token).ConfigureAwait(false);
        }

        private static GatewayDecision OverShare(string resource, RequestContext context, S3RequestState state, bool head)
        {
            return Error(503, S3ErrorCodes.SlowDown, "Please reduce your request rate.", resource, context, state, head, 1);
        }

        private async Task<GatewayDecision> MissingBucketAsync(RequestContext context, OperationScope scope, string resource, S3RequestState state, bool head, CancellationToken token)
        {
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(resource, context, state, head);
            try
            {
                // Another tenant's bucket looks exactly like a missing one, so the attempt is accounted as a denial.
                _Authorization.AuditSink?.NotFound(context, scope, "The bucket does not exist in the caller's tenant.");
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "audit sink failed: " + ex.Message);
            }

            return Error(404, S3ErrorCodes.NoSuchBucket, "The specified bucket does not exist.", resource, context, state, head, null);
        }

        private GatewayDecision Forward(RequestContext context, S3ClassifiedRequest classified, S3BucketMapping bucket, S3BucketMapping? source, S3RequestState state)
        {
            Stopwatch watch = Stopwatch.StartNew();
            GatewayDecision decision = GatewayDecision.Continue();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteIn))
            {
                decision.RewritePath = "/" + bucket.BackendName + classified.RawRemainder;
                if (source != null && classified.CopySource != null) decision.SetHeader("x-amz-copy-source", classified.CopySource.Rewrite(source.BackendName));
            }

            decision.Identity = (context.TenantId ?? String.Empty) + "/" + (context.Authentication.PrincipalId ?? String.Empty);
            decision.State = state;
            decision.ResponseMode = GatewayResponseModeEnum.Buffered;
            decision.ResponseBufferLimitBytes = classified.RewritesBody ? _Options.ListBufferLimitBytes : _Options.ErrorBufferLimitBytes;
            decision.OnUnbufferableResponse = classified.RewritesBody ? UnbufferableResponseEnum.Fail502 : UnbufferableResponseEnum.PassThrough;
            decision.CaptureBodies = false;
            if (classified.Operation != null) decision.AddHistoryTag("s3.operation", classified.Operation);
            WardenTelemetry.RecordStage(ProtocolEnum.S3, RequestStageEnum.Rewrite, watch.Elapsed.TotalSeconds);
            return decision;
        }

        private async Task<AuthorizationDecision> AuthorizeAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token)
        {
            Stopwatch watch = Stopwatch.StartNew();
            AuthorizationDecision decision;
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Authorize))
            {
                decision = await _Authorization.AuthorizeAsync(context, scope, resourceId, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.S3, RequestStageEnum.Authorize, watch.Elapsed.TotalSeconds);
            WardenTelemetry.RecordAuthorization(decision.Result, scope.RequestType);
            return decision;
        }

        private static bool HasDotSegment(string rawRemainder)
        {
            if (String.IsNullOrEmpty(rawRemainder)) return false;
            foreach (string segment in rawRemainder.Split('/'))
            {
                if (segment.Length == 0 || segment.Length > 9) continue;
                string decoded = Encoding.UTF8.GetString(SigV4.PercentDecode(segment));
                if (decoded == "." || decoded == "..") return true;
            }

            return false;
        }

        private static S3ClassifiedRequest Classify(GatewayDecisionContext gateway, string path, S3RequestState state)
        {
            S3ClassifiedRequest classified;
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Classify))
            {
                Dictionary<string, string> query = SigV4.QueryValues(gateway.QueryString);
                classified = S3RequestClassifier.Classify(gateway.Method, path, query, gateway.Headers.Get("x-amz-copy-source"));

                // A read naming a snapshot (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN4.2) reads the bucket's snapshot: SnapshotContent:Read on
                // the bucket. Anything else naming one keeps its own scope, and the node refuses it with 405.
                string? snapshotQuery;
                bool namesSnapshot = !String.IsNullOrWhiteSpace(gateway.Headers.Get(OperationScopeMap.S3SnapshotHeader))
                    || (query.TryGetValue(OperationScopeMap.S3SnapshotQuery, out snapshotQuery) && !String.IsNullOrWhiteSpace(snapshotQuery));
                if (namesSnapshot) classified.Scope = OperationScopeMap.WithSnapshot(classified.Operation, classified.Scope, true);
            }

            state.Operation = classified.Operation;
            state.RewritesBody = classified.RewritesBody;
            state.Outcomes = S3OutcomeTelemetry.From(gateway.Headers, gateway.QueryString, classified.Operation);
            return classified;
        }

        /// <summary>
        /// The bucket a virtual-hosted request's host names (S17), from the tenant's own <c>S3BaseDomain</c> or a shared
        /// <c>DataPlane.S3Protocol.BaseDomains</c> entry (the longest match wins), or null for a path-style request: a host
        /// that is a base domain itself, an IP address, or matches none.
        /// </summary>
        private string? VirtualBucket(string? host, Tenant? tenant)
        {
            if (String.IsNullOrEmpty(host)) return null;
            List<string> domains = new List<string>(_Options.BaseDomains);
            string own = S3VirtualHost.Normalize(tenant?.S3BaseDomain);
            if (own.Length > 0) domains.Add(own);
            string? bucket;
            string? domain;
            return S3VirtualHost.TryGetBucket(host, domains, out bucket, out domain) ? bucket : null;
        }

        /// <summary>
        /// The exposed headers of a forwarded response, with the names of its <c>x-amz-meta-*</c> headers added (S08), so
        /// a browser script can read an object's user metadata: CORS has no wildcard for a header prefix.
        /// </summary>
        private static string ExposedWithUserMetadata(NameValueCollection headers)
        {
            return S3Cors.ExposedWithUserMetadata(_ExposedHeaders, headers);
        }

        /// <summary>
        /// The scheme and authority the client addressed (S01.4, for an absolute <c>Location</c>): the client-facing
        /// scheme and host, with the port of the <c>Host</c> header when it names the same host. Null without a host.
        /// </summary>
        private static string? PublicOriginOf(GatewayDecisionContext gateway)
        {
            string? header = gateway.Headers.Get("Host")?.Trim();
            string? host = gateway.Host;
            if (String.IsNullOrWhiteSpace(host)) host = header;
            else if (!String.IsNullOrEmpty(header) && header.StartsWith(host + ":", StringComparison.OrdinalIgnoreCase)) host = header;
            if (String.IsNullOrWhiteSpace(host)) return null;
            string scheme = String.IsNullOrEmpty(gateway.Scheme) ? "http" : gateway.Scheme.ToLowerInvariant();
            return scheme + "://" + host;
        }

        private static void Fill(S3RequestState state, RequestContext context)
        {
            state.TenantId = context.TenantId;
            state.OwnerName = context.Authentication.Tenant?.Name;
            state.UserId = context.UserId;
            state.PrincipalName = RequestHistoryState.PrincipalNameOf(context);
        }

        private static bool IsPreflight(GatewayDecisionContext gateway)
        {
            return String.Equals(gateway.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase)
                && !String.IsNullOrEmpty(gateway.Headers.Get("Origin"))
                && !String.IsNullOrEmpty(gateway.Headers.Get("Access-Control-Request-Method"));
        }

        private GatewayDecision Preflight(GatewayDecisionContext gateway, RequestContext context, S3RequestState state)
        {
            Fill(state, context);
            state.Operation = "Preflight";

            // S21.1: the same rules as a node's S3.CorsOrigins (S3Cors.EvaluatePreflight): the origin listed, the method
            // one S3 takes, and every requested header an HTTP token S3 accepts (Content-*, x-amz-*, If-*, ...), echoed
            // back. Allowed: 200, as Amazon S3 answers. Refused: 403 AccessForbidden with no CORS headers.
            string? requestMethod = gateway.Headers.Get("Access-Control-Request-Method");
            NameValueCollection? headers = S3Cors.EvaluatePreflight(_CorsOrigins(), state.Origin, requestMethod, gateway.Headers.Get("Access-Control-Request-Headers"), _ExposedHeaders);
            int status = headers == null ? 403 : 200;
            WardenTelemetry.RecordRequest(ProtocolEnum.S3, WardenTelemetry.OutcomeOf(status));
            NameValueCollection all = RequestIdHeaders(context, null);
            if (headers != null) all.Add(headers);
            byte[] body = headers == null ? Encoding.UTF8.GetBytes(S3Cors.ForbiddenXml(requestMethod, context.RequestId)) : Array.Empty<byte>();
            GatewayDecision decision = GatewayDecision.Respond(status, S3Xml.ContentType, body, all);
            decision.State = state;
            return decision;
        }

        private static Func<S3Options> Fixed(S3Options options)
        {
            return () => options;
        }

        private static GatewayDecision Denied(string resource, RequestContext context, S3RequestState state, bool head)
        {
            return Error(403, S3ErrorCodes.AccessDenied, "Access Denied", resource, context, state, head, null);
        }

        private static string Shown(string path)
        {
            // The query is left out: a presigned URL carries the access key and signature there.
            return path.Length > 256 ? path.Substring(0, 256) + "..." : path;
        }

        private static GatewayDecision Error(int status, string code, string message, string? resource, RequestContext context, S3RequestState state, bool head, int? retryAfterSeconds, IReadOnlyList<KeyValuePair<string, string>>? elements = null)
        {
            Fill(state, context);
            WardenTelemetry.RecordRequest(ProtocolEnum.S3, WardenTelemetry.OutcomeOf(status));
            state.Outcomes?.RecordAnswer(status);
            byte[] body = head ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(S3Xml.Error(code, message, resource, context.RequestId, null, null, elements));
            GatewayDecision decision = GatewayDecision.Respond(status, S3Xml.ContentType, body, RequestIdHeaders(context, retryAfterSeconds));
            decision.State = state;
            return decision;
        }

        private static NameValueCollection RequestIdHeaders(RequestContext context, int? retryAfterSeconds)
        {
            NameValueCollection headers = new NameValueCollection();
            headers.Add("x-amz-request-id", context.RequestId);
            if (retryAfterSeconds != null) headers.Add("Retry-After", retryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture));
            return headers;
        }
    }
}
