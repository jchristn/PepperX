namespace PepperX.Warden.Core.Telemetry
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Text;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The one place Warden's metric and span names are defined (W6.6, W6.7; <c>TELEMETRY_REQUIREMENTS.md</c>): the
    /// <c>PepperX.Warden</c> meter and activity source, every instrument, and typed recording methods. Instruments emit
    /// through the .NET base class library and cost almost nothing until a collector subscribes. Labels are bounded:
    /// enums become snake_case names, and free-text label arguments must come from a fixed vocabulary (they are cut to
    /// 64 characters, and null becomes <c>unknown</c>). No tenant, principal, container, key, or address is ever a
    /// label. Recording never throws. Thread-safe.
    /// </summary>
    public static class WardenTelemetry
    {
        /// <summary>
        /// Meter and activity source name.
        /// </summary>
        public const string SourceName = "PepperX.Warden";

        /// <summary>
        /// Authentication outcomes by scheme (<c>AUTHENTICATION.md</c>). Labels: <c>scheme</c>, <c>result</c>.
        /// </summary>
        public const string AuthRequestsTotal = "auth_requests_total";

        /// <summary>
        /// Session lifecycle events. Labels: <c>event</c>, <c>principal_type</c>.
        /// </summary>
        public const string SessionEventsTotal = "session_events_total";

        /// <summary>
        /// RBAC and credential control-plane changes. Label: <c>mutation</c>.
        /// </summary>
        public const string RbacMutationsTotal = "rbac_mutations_total";

        /// <summary>
        /// Authorization outcomes. Labels: <c>result</c>, <c>request_type</c>.
        /// </summary>
        public const string AuthzRequestsTotal = "authz_requests_total";

        /// <summary>
        /// Authorization denials. Labels: <c>reason</c>, <c>required_permission</c>, <c>resource_type</c>.
        /// </summary>
        public const string AuthzDenialsTotal = "authz_denials_total";

        /// <summary>
        /// Requests by protocol and outcome. Labels: <c>protocol</c>, <c>outcome</c>.
        /// </summary>
        public const string RequestsTotal = "warden_requests_total";

        /// <summary>
        /// Per-stage duration in seconds. Labels: <c>protocol</c>, <c>stage</c>.
        /// </summary>
        public const string RequestDurationSeconds = "warden_request_duration_seconds";

        /// <summary>
        /// Duration in seconds of NFS and SMB operations, from Warden's receipt to its answer. Labels: <c>protocol</c>,
        /// <c>operation</c> (a fixed set per protocol), <c>outcome</c>.
        /// </summary>
        public const string FileOperationDurationSeconds = "warden_file_operation_duration_seconds";

        /// <summary>
        /// Name rewrite failures. Label: <c>protocol</c>.
        /// </summary>
        public const string RewriteErrorsTotal = "warden_rewrite_errors_total";

        /// <summary>
        /// Frontend containers by state (a gauge). Label: <c>state</c>.
        /// </summary>
        public const string ContainersTotal = "warden_containers_total";

        /// <summary>
        /// Reconciler findings by kind. Label: <c>kind</c>.
        /// </summary>
        public const string ReconcileFindingsTotal = "warden_reconcile_findings_total";

        /// <summary>
        /// Cache events. Labels: <c>cache</c>, <c>event</c>.
        /// </summary>
        public const string CacheEventsTotal = "warden_cache_events_total";

        /// <summary>
        /// Calls to PepperX nodes. Labels: <c>surface</c>, <c>outcome</c>.
        /// </summary>
        public const string BackendCallsTotal = "warden_backend_calls_total";

        /// <summary>
        /// Calls to the shared state store. Labels: <c>operation</c>, <c>outcome</c>.
        /// </summary>
        public const string SharedStateCallsTotal = "warden_shared_state_calls_total";

        /// <summary>
        /// Request history entries dropped (queue full, write failed, or unbuildable).
        /// </summary>
        public const string HistoryDroppedTotal = "warden_history_dropped_total";

        /// <summary>
        /// Open long-lived connections (RESP, WebSocket, MCP over TCP, NFS, SMB). Label: <c>protocol</c>.
        /// </summary>
        public const string Connections = "warden_connections";

        /// <summary>
        /// Tenant slots (<c>Backend.TenantShare</c>) held by requests now, over all tenants.
        /// </summary>
        public const string TenantSlotsHeld = "warden_tenant_slots_held";

        /// <summary>
        /// Audit records that could not be written (an addition to the W6.6 list, so a failing audit store is visible).
        /// </summary>
        public const string AuditWriteErrorsTotal = "warden_audit_write_errors_total";

        /// <summary>
        /// S3 requests answered (forwarded or answered by Warden), by operation, status class (<c>not_modified</c> for a
        /// <c>304</c>), and how they authenticated (S25). Labels: <c>operation</c>, <c>status_class</c>, <c>auth</c>.
        /// </summary>
        public const string S3RequestsTotal = "warden_s3_requests_total";

        /// <summary>
        /// Conditional S3 requests by outcome (<c>passed</c>, <c>not_modified</c>, <c>precondition_failed</c>,
        /// <c>conflict</c>, <c>error</c>), from the node's answer (S25). Labels: <c>operation</c>, <c>outcome</c>.
        /// </summary>
        public const string S3ConditionalRequestsTotal = "warden_s3_conditional_requests_total";

        /// <summary>
        /// S3 uploads that sent a checksum, by algorithm and the node's verdict (<c>verified</c>, <c>mismatch</c>,
        /// <c>invalid</c>) (S25). Labels: <c>operation</c>, <c>algorithm</c>, <c>outcome</c>.
        /// </summary>
        public const string S3ChecksumsTotal = "warden_s3_checksums_total";

        /// <summary>
        /// S3 requests refused for a header PepperX cannot honor, by header family and by who refused it (<c>warden</c>
        /// before forwarding, <c>node</c> in a forwarded answer) (S25). Labels: <c>operation</c>, <c>header_family</c>,
        /// <c>refused_by</c>.
        /// </summary>
        public const string S3RefusedHeadersTotal = "warden_s3_refused_headers_total";

        /// <summary>
        /// Signed streaming S3 uploads (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c> and <c>-TRAILER</c>) whose chunk and
        /// trailer signatures Warden checked as the body streamed (S19.3, S25), by outcome: <c>verified</c> (every chunk
        /// and the trailer verified, the body handed on whole) or <c>failed</c> (refused with
        /// <c>403 SignatureDoesNotMatch</c>, the upstream request aborted). Labels: <c>operation</c>, <c>outcome</c>.
        /// </summary>
        public const string S3ChunkSignaturesTotal = "warden_s3_chunk_signatures_total";

        /// <summary>
        /// Span name prefix of the stage spans.
        /// </summary>
        public const string StageSpanPrefix = "stage:";

        /// <summary>
        /// The meter. Never null.
        /// </summary>
        public static Meter Meter { get; } = new Meter(SourceName, Constants.ProductVersion);

        /// <summary>
        /// The activity source. Never null.
        /// </summary>
        public static ActivitySource ActivitySource { get; } = new ActivitySource(SourceName, Constants.ProductVersion);

        private static readonly Counter<long> _AuthRequests = Meter.CreateCounter<long>(AuthRequestsTotal, null, "Authentication outcomes by scheme.");
        private static readonly Counter<long> _SessionEvents = Meter.CreateCounter<long>(SessionEventsTotal, null, "Session lifecycle events.");
        private static readonly Counter<long> _RbacMutations = Meter.CreateCounter<long>(RbacMutationsTotal, null, "RBAC and credential control-plane changes.");
        private static readonly Counter<long> _AuthzRequests = Meter.CreateCounter<long>(AuthzRequestsTotal, null, "Authorization outcomes.");
        private static readonly Counter<long> _AuthzDenials = Meter.CreateCounter<long>(AuthzDenialsTotal, null, "Authorization denials.");
        private static readonly Counter<long> _Requests = Meter.CreateCounter<long>(RequestsTotal, null, "Requests by protocol and outcome.");
        // Bucket boundaries in seconds, as PepperX's own duration histograms use. Without them the SDK's default boundaries
        // (meant for milliseconds) put every stage in the 0 to 5 bucket, so every p95 read about 4.75 s. Inline, because
        // static fields initialize in declaration order.
        private static readonly Histogram<double> _StageDuration = Meter.CreateHistogram<double>(
            RequestDurationSeconds,
            "s",
            "Per-stage request duration.",
            tags: null,
            advice: new InstrumentAdvice<double>
            {
                HistogramBucketBoundaries = new double[] { 0.0001, 0.00025, 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10, 30, 60, 300 }
            });
        private static readonly Histogram<double> _FileDuration = Meter.CreateHistogram<double>(
            FileOperationDurationSeconds,
            "s",
            "NFS and SMB operation duration through Warden.",
            tags: null,
            advice: new InstrumentAdvice<double>
            {
                HistogramBucketBoundaries = new double[] { 0.0001, 0.00025, 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10, 30, 60, 300 }
            });
        private static readonly Counter<long> _RewriteErrors = Meter.CreateCounter<long>(RewriteErrorsTotal, null, "Name rewrite failures.");
        private static readonly Counter<long> _ReconcileFindings = Meter.CreateCounter<long>(ReconcileFindingsTotal, null, "Reconciler findings.");
        private static readonly Counter<long> _CacheEvents = Meter.CreateCounter<long>(CacheEventsTotal, null, "Cache hits, misses, and invalidations.");
        private static readonly Counter<long> _BackendCalls = Meter.CreateCounter<long>(BackendCallsTotal, null, "Calls to PepperX nodes.");
        private static readonly Counter<long> _SharedStateCalls = Meter.CreateCounter<long>(SharedStateCallsTotal, null, "Calls to the shared state store.");
        private static readonly Counter<long> _HistoryDropped = Meter.CreateCounter<long>(HistoryDroppedTotal, null, "Request history entries dropped.");
        private static readonly UpDownCounter<long> _Connections = Meter.CreateUpDownCounter<long>(Connections, null, "Open long-lived connections.");
        private static readonly UpDownCounter<long> _TenantSlots = Meter.CreateUpDownCounter<long>(TenantSlotsHeld, null, "Tenant slots held by requests.");
        private static readonly Counter<long> _AuditWriteErrors = Meter.CreateCounter<long>(AuditWriteErrorsTotal, null, "Audit records that could not be written.");
        private static readonly Counter<long> _S3Requests = Meter.CreateCounter<long>(S3RequestsTotal, null, "S3 requests by operation, status class, and authentication.");
        private static readonly Counter<long> _S3Conditional = Meter.CreateCounter<long>(S3ConditionalRequestsTotal, null, "Conditional S3 requests by outcome.");
        private static readonly Counter<long> _S3Checksums = Meter.CreateCounter<long>(S3ChecksumsTotal, null, "S3 upload checksums by algorithm and outcome.");
        private static readonly Counter<long> _S3ChunkSignatures = Meter.CreateCounter<long>(S3ChunkSignaturesTotal, null, "Signed streaming S3 uploads whose chunk signatures Warden checked, by outcome.");
        private static readonly Counter<long> _S3RefusedHeaders = Meter.CreateCounter<long>(S3RefusedHeadersTotal, null, "S3 requests refused for a header, by family.");
        private static readonly ConcurrentDictionary<string, long> _ContainerCounts = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<Enum, string> _Labels = new ConcurrentDictionary<Enum, string>();
        private static readonly ObservableGauge<long> _Containers = Meter.CreateObservableGauge<long>(ContainersTotal, ObserveContainers, null, "Frontend containers by state.");

        /// <summary>
        /// Record an authentication outcome.
        /// </summary>
        /// <param name="scheme">Scheme, or null when none was detected (<c>none</c>).</param>
        /// <param name="result">Result.</param>
        public static void RecordAuthentication(AuthSchemeEnum? scheme, AuthenticationResultEnum result)
        {
            Add(_AuthRequests, new KeyValuePair<string, object?>("scheme", scheme.HasValue ? Label(scheme.Value) : "none"), new KeyValuePair<string, object?>("result", Label(result)));
        }

        /// <summary>
        /// Record a session event.
        /// </summary>
        /// <param name="sessionEvent">Event.</param>
        /// <param name="principalType">Principal type, or null (<c>unknown</c>).</param>
        public static void RecordSessionEvent(SessionEventEnum sessionEvent, PrincipalTypeEnum? principalType)
        {
            Add(_SessionEvents, new KeyValuePair<string, object?>("event", Label(sessionEvent)), new KeyValuePair<string, object?>("principal_type", principalType.HasValue ? Label(principalType.Value) : "unknown"));
        }

        /// <summary>
        /// Record an RBAC or credential mutation.
        /// </summary>
        /// <param name="mutation">Mutation.</param>
        public static void RecordRbacMutation(RbacMutationEnum mutation)
        {
            Add(_RbacMutations, new KeyValuePair<string, object?>("mutation", Label(mutation)));
        }

        /// <summary>
        /// Record an authorization outcome.
        /// </summary>
        /// <param name="result">Result.</param>
        /// <param name="requestType">Request type from the operation scope map, or null.</param>
        public static void RecordAuthorization(AuthorizationResultEnum result, string? requestType)
        {
            Add(_AuthzRequests, new KeyValuePair<string, object?>("result", Label(result)), new KeyValuePair<string, object?>("request_type", Bounded(requestType)));
        }

        /// <summary>
        /// Record an authorization denial.
        /// </summary>
        /// <param name="reason">Reason code from a fixed set (for example the result name or <c>owner_ceiling</c>), not free
        /// text.</param>
        /// <param name="requiredPermission">Required operation, or null.</param>
        /// <param name="resourceType">Resource type, or null.</param>
        public static void RecordDenial(string? reason, string? requiredPermission, string? resourceType)
        {
            Add(_AuthzDenials,
                new KeyValuePair<string, object?>("reason", Bounded(reason)),
                new KeyValuePair<string, object?>("required_permission", Bounded(requiredPermission)),
                new KeyValuePair<string, object?>("resource_type", Bounded(resourceType)));
        }

        /// <summary>
        /// Record a finished request.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="outcome">Outcome.</param>
        public static void RecordRequest(ProtocolEnum protocol, RequestOutcomeEnum outcome)
        {
            Add(_Requests, new KeyValuePair<string, object?>("protocol", Label(protocol)), new KeyValuePair<string, object?>("outcome", Label(outcome)));
        }

        /// <summary>
        /// The outcome for a status code: below 400 success, 401 unauthenticated, 403 denied, 502 to 504 backend error,
        /// other 4xx client error, other 5xx server error.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <returns>The outcome.</returns>
        public static RequestOutcomeEnum OutcomeOf(int statusCode)
        {
            if (statusCode < 400) return RequestOutcomeEnum.Success;
            if (statusCode == 401) return RequestOutcomeEnum.Unauthenticated;
            if (statusCode == 403) return RequestOutcomeEnum.Denied;
            if (statusCode >= 502 && statusCode <= 504) return RequestOutcomeEnum.BackendError;
            if (statusCode < 500) return RequestOutcomeEnum.ClientError;
            return RequestOutcomeEnum.ServerError;
        }

        /// <summary>
        /// Record one stage's duration.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="stage">Stage.</param>
        /// <param name="seconds">Duration in seconds; negative values are recorded as 0.</param>
        public static void RecordStage(ProtocolEnum protocol, RequestStageEnum stage, double seconds)
        {
            try
            {
                _StageDuration.Record(seconds < 0 ? 0 : seconds, new KeyValuePair<string, object?>("protocol", Label(protocol)), new KeyValuePair<string, object?>("stage", Label(stage)));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record a finished NFS or SMB operation.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation from the protocol's fixed set.</param>
        /// <param name="outcome">Outcome.</param>
        /// <param name="seconds">Duration in seconds; negative values are recorded as 0.</param>
        public static void RecordFileOperation(ProtocolEnum protocol, string operation, RequestOutcomeEnum outcome, double seconds)
        {
            try
            {
                _FileDuration.Record(seconds < 0 ? 0 : seconds,
                    new KeyValuePair<string, object?>("protocol", Label(protocol)),
                    new KeyValuePair<string, object?>("operation", Bounded(operation)),
                    new KeyValuePair<string, object?>("outcome", Label(outcome)));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record a rewrite failure.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        public static void RecordRewriteError(ProtocolEnum protocol)
        {
            Add(_RewriteErrors, new KeyValuePair<string, object?>("protocol", Label(protocol)));
        }

        /// <summary>
        /// Set the current number of frontend containers in a state (the gauge reports the latest value per state).
        /// </summary>
        /// <param name="state">State name from a fixed set (for example <c>Active</c>).</param>
        /// <param name="count">Count; negative values are stored as 0.</param>
        public static void SetContainerCount(string state, long count)
        {
            _ContainerCounts[Bounded(state)] = count < 0 ? 0 : count;
        }

        /// <summary>
        /// Record a reconciler finding.
        /// </summary>
        /// <param name="kind">Finding kind from a fixed set (for example <c>orphan</c>).</param>
        public static void RecordReconcileFinding(string kind)
        {
            Add(_ReconcileFindings, new KeyValuePair<string, object?>("kind", Bounded(kind)));
        }

        /// <summary>
        /// Record a cache event.
        /// </summary>
        /// <param name="cache">Cache name from a fixed set (for example <c>permissions</c>).</param>
        /// <param name="cacheEvent">Event from a fixed set (<c>hit</c>, <c>miss</c>, <c>invalidate</c>, <c>evict</c>).</param>
        public static void RecordCacheEvent(string cache, string cacheEvent)
        {
            Add(_CacheEvents, new KeyValuePair<string, object?>("cache", Bounded(cache)), new KeyValuePair<string, object?>("event", Bounded(cacheEvent)));
        }

        /// <summary>
        /// Record a call to a PepperX node.
        /// </summary>
        /// <param name="surface">Surface from a fixed set (<c>rest</c>, <c>s3</c>, <c>resp</c>, and so on).</param>
        /// <param name="outcome">Outcome from a fixed set (<c>success</c>, <c>error</c>, <c>timeout</c>).</param>
        public static void RecordBackendCall(string surface, string outcome)
        {
            Add(_BackendCalls, new KeyValuePair<string, object?>("surface", Bounded(surface)), new KeyValuePair<string, object?>("outcome", Bounded(outcome)));
        }

        /// <summary>
        /// Record a call to the shared state store.
        /// </summary>
        /// <param name="operation">Operation from a fixed set (<c>get</c>, <c>incr</c>, <c>publish</c>, and so on).</param>
        /// <param name="outcome">Outcome from a fixed set (<c>success</c>, <c>error</c>, <c>fallback</c>).</param>
        public static void RecordSharedStateCall(string operation, string outcome)
        {
            Add(_SharedStateCalls, new KeyValuePair<string, object?>("operation", Bounded(operation)), new KeyValuePair<string, object?>("outcome", Bounded(outcome)));
        }

        /// <summary>
        /// Record a dropped request history entry.
        /// </summary>
        public static void RecordHistoryDropped()
        {
            Add(_HistoryDropped);
        }

        /// <summary>
        /// Record an audit record that could not be written.
        /// </summary>
        public static void RecordAuditWriteError()
        {
            Add(_AuditWriteErrors);
        }

        /// <summary>
        /// Record that a request took a slot of its tenant.
        /// </summary>
        public static void TenantSlotTaken()
        {
            AddTenantSlots(1);
        }

        /// <summary>
        /// Record that a request gave its tenant's slot back.
        /// </summary>
        public static void TenantSlotFreed()
        {
            AddTenantSlots(-1);
        }

        /// <summary>
        /// Record a long-lived connection opening.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        public static void ConnectionOpened(ProtocolEnum protocol)
        {
            AddDelta(protocol, 1);
        }

        /// <summary>
        /// Record a long-lived connection closing.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        public static void ConnectionClosed(ProtocolEnum protocol)
        {
            AddDelta(protocol, -1);
        }

        /// <summary>
        /// Count an answered S3 request (S25).
        /// </summary>
        /// <param name="operation">S3 operation name, or null (<c>unknown</c>).</param>
        /// <param name="statusClass">Status class label (<c>PepperX.Core.S3.S3TelemetryLabels.StatusClass</c>).</param>
        /// <param name="auth">Authentication label.</param>
        public static void RecordS3Request(string? operation, string statusClass, string auth)
        {
            Add(_S3Requests, new KeyValuePair<string, object?>("operation", Bounded(operation)), new KeyValuePair<string, object?>("status_class", Bounded(statusClass)), new KeyValuePair<string, object?>("auth", Bounded(auth)));
        }

        /// <summary>
        /// Count a conditional S3 request's outcome (S25).
        /// </summary>
        /// <param name="operation">S3 operation name, or null.</param>
        /// <param name="outcome">Conditional outcome label.</param>
        public static void RecordS3Conditional(string? operation, string outcome)
        {
            Add(_S3Conditional, new KeyValuePair<string, object?>("operation", Bounded(operation)), new KeyValuePair<string, object?>("outcome", Bounded(outcome)));
        }

        /// <summary>
        /// Count an S3 upload checksum's outcome (S25).
        /// </summary>
        /// <param name="operation">S3 operation name, or null.</param>
        /// <param name="algorithm">Algorithm label.</param>
        /// <param name="outcome">Checksum outcome label.</param>
        public static void RecordS3Checksum(string? operation, string algorithm, string outcome)
        {
            Add(_S3Checksums, new KeyValuePair<string, object?>("operation", Bounded(operation)), new KeyValuePair<string, object?>("algorithm", Bounded(algorithm)), new KeyValuePair<string, object?>("outcome", Bounded(outcome)));
        }

        /// <summary>
        /// Count a signed streaming upload whose chunk signatures Warden checked (S19.3, S25).
        /// </summary>
        /// <param name="operation">S3 operation name, or null.</param>
        /// <param name="outcome"><c>verified</c> or <c>failed</c>.</param>
        public static void RecordS3ChunkSignature(string? operation, string outcome)
        {
            Add(_S3ChunkSignatures, new KeyValuePair<string, object?>("operation", Bounded(operation)), new KeyValuePair<string, object?>("outcome", Bounded(outcome)));
        }

        /// <summary>
        /// Count an S3 request refused for a header (S25).
        /// </summary>
        /// <param name="operation">S3 operation name, or null.</param>
        /// <param name="family">Header family label.</param>
        /// <param name="refusedBy"><c>warden</c> or <c>node</c>.</param>
        public static void RecordS3RefusedHeader(string? operation, string family, string refusedBy)
        {
            Add(_S3RefusedHeaders, new KeyValuePair<string, object?>("operation", Bounded(operation)), new KeyValuePair<string, object?>("header_family", Bounded(family)), new KeyValuePair<string, object?>("refused_by", Bounded(refusedBy)));
        }

        /// <summary>
        /// Start a stage span (<c>stage:Classify</c> and so on), nested under the current activity (Switchboard's or
        /// Watson's request span).
        /// </summary>
        /// <param name="stage">Stage.</param>
        /// <returns>The span, or null when nothing listens. Dispose it to end it.</returns>
        public static Activity? StartStage(StageSpanEnum stage)
        {
            try
            {
                return ActivitySource.StartActivity(StageSpanPrefix + stage.ToString(), ActivityKind.Internal);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Start the span of an NFS or SMB operation, named <c>{protocol} {operation}</c>.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation from the protocol's fixed set.</param>
        /// <returns>The span, or null when nothing listens. Dispose it to end it.</returns>
        public static Activity? StartFileOperation(ProtocolEnum protocol, string operation)
        {
            if (!ActivitySource.HasListeners()) return null;
            try
            {
                Activity? activity = ActivitySource.StartActivity(Label(protocol) + " " + Bounded(operation), ActivityKind.Internal);
                activity?.SetTag("warden.protocol", Label(protocol));
                activity?.SetTag("warden.operation", operation);
                return activity;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Start a client span for a backend call, named <c>{service} {operation}</c>.
        /// </summary>
        /// <param name="service">Service from a fixed set (<c>pepperx</c>, <c>shared-state</c>, <c>database</c>).</param>
        /// <param name="operation">Operation from a fixed set.</param>
        /// <returns>The span, or null when nothing listens.</returns>
        public static Activity? StartBackendCall(string service, string operation)
        {
            try
            {
                Activity? activity = ActivitySource.StartActivity(Bounded(service) + " " + Bounded(operation), ActivityKind.Client);
                activity?.SetTag("warden.service", service);
                activity?.SetTag("warden.operation", operation);
                return activity;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The W3C <c>traceparent</c> header value for propagating an activity's trace context to PepperX.
        /// </summary>
        /// <param name="activity">Activity, or null for <see cref="Activity.Current"/>.</param>
        /// <returns>The header value, or null when there is no W3C activity.</returns>
        public static string? TraceParent(Activity? activity = null)
        {
            Activity? current = activity ?? Activity.Current;
            if (current == null || current.IdFormat != ActivityIdFormat.W3C) return null;
            return current.Id;
        }

        /// <summary>
        /// The trace ID of the current activity, or null.
        /// </summary>
        /// <returns>32 hexadecimal characters, or null.</returns>
        public static string? CurrentTraceId()
        {
            Activity? current = Activity.Current;
            if (current == null || current.IdFormat != ActivityIdFormat.W3C) return null;
            return current.TraceId.ToHexString();
        }

        /// <summary>
        /// The snake_case label value of an enum (<c>DeniedExplicit</c> becomes <c>denied_explicit</c>); <c>NotFound</c>
        /// becomes <c>notfound</c> as <c>AUTHENTICATION.md</c> writes it.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>The label. Never null.</returns>
        public static string Label(Enum value)
        {
            return _Labels.GetOrAdd(value, v => Snake(v.ToString()));
        }

        private static string Snake(string name)
        {
            if (name == "NotFound") return "notfound";
            StringBuilder sb = new StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (Char.IsUpper(c) && i > 0 && !Char.IsUpper(name[i - 1])) sb.Append('_');
                sb.Append(Char.ToLowerInvariant(c));
            }

            return sb.ToString();
        }

        private static string Bounded(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "unknown";
            return value.Length > 64 ? value.Substring(0, 64) : value;
        }

        private static IEnumerable<Measurement<long>> ObserveContainers()
        {
            List<Measurement<long>> measurements = new List<Measurement<long>>();
            foreach (KeyValuePair<string, long> pair in _ContainerCounts)
            {
                measurements.Add(new Measurement<long>(pair.Value, new KeyValuePair<string, object?>("state", pair.Key)));
            }

            return measurements;
        }

        private static void AddDelta(ProtocolEnum protocol, long delta)
        {
            try
            {
                _Connections.Add(delta, new KeyValuePair<string, object?>("protocol", Label(protocol)));
            }
            catch (Exception)
            {
            }
        }

        private static void AddTenantSlots(long delta)
        {
            try
            {
                _TenantSlots.Add(delta);
            }
            catch (Exception)
            {
            }
        }

        private static void Add(Counter<long> counter, params KeyValuePair<string, object?>[] tags)
        {
            try
            {
                counter.Add(1, tags);
            }
            catch (Exception)
            {
            }
        }
    }
}
