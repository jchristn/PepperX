namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net.Security;
    using System.Security.Cryptography.X509Certificates;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane.Mcp;
    using PepperX.Warden.Server.DataPlane.Rest;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// Serves one MCP over TCP connection (W13). Messages are framed with <c>Content-Length</c> headers or as
    /// newline-delimited JSON, detected from the first byte as PepperX does, and answered in the client's framing.
    /// Before authentication only <c>warden/authenticate</c> is answered (Q7); every other request is JSON-RPC error
    /// <c>-32040</c>. After it succeeds, one node connection is dialed (PROXY v2 per the endpoint), and every message is
    /// classified, authorized, and rewritten with the MCP over HTTP classifier (W10, <see cref="McpMessageClassifier"/>);
    /// the node's replies are rewritten by plan, Warden's refusals in a batch join the node's reply array, and server
    /// pings and notifications pass through with the strictest rewriting (dropped when they name a container). An
    /// authorization change that invalidates the credentials closes the connection after a JSON-RPC error (W13.2).
    /// <para>
    /// Two tasks run per connection: the client loop (reads, decides, writes to the node) and the node loop (reads,
    /// rewrites, writes to the client). Writes to each side are serialized by a gate; the in-flight request table is
    /// shared under a lock. Created per connection by <see cref="McpTcpSessionHandlerFactory"/>.
    /// </para>
    /// </summary>
    public sealed class McpTcpSessionHandler : ITcpSessionHandler
    {
        /// <summary>
        /// The authenticated tenant, or null before authentication and for a system administrator with no tenant.
        /// </summary>
        public string? TenantId
        {
            get
            {
                return _Context?.TenantId;
            }
        }

        /// <summary>
        /// Whether the connection has authenticated.
        /// </summary>
        public bool IsAuthenticated
        {
            get
            {
                return _Context != null;
            }
        }

        private const string _Header = "[McpTcpSessionHandler] ";
        private const int _MaxServerRequests = 4096;
        private static readonly JsonSerializerOptions _Write = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private readonly McpTcpSessionHandlerFactory _Owner;
        private readonly TcpSessionContext _Session;
        private Stream _Client;
        private SslStream? _Tls = null;
        private readonly string _ConnectionTag;
        private readonly object _Lock = new object();
        private readonly Dictionary<string, McpRequestState> _Pending = new Dictionary<string, McpRequestState>(StringComparer.Ordinal);
        private readonly HashSet<string> _ServerRequests = new HashSet<string>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _ClientWriteGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _NodeWriteGate = new SemaphoreSlim(1, 1);
        private readonly RequestHistoryState _History = new RequestHistoryState();

        private CancellationTokenSource? _Closing = null;
        private TcpOriginConnection? _Origin = null;
        private Task? _NodeTask = null;
        private McpRequestState _Strict = new McpRequestState();
        private volatile RequestContext? _Context = null;
        private volatile AuthenticationRequest? _AuthRequest = null;
        private volatile McpTcpFramingEnum _Framing = McpTcpFramingEnum.Unknown;
        private volatile bool _Raw = false;
        private volatile bool _Detaching = false;
        private volatile bool _Draining = false;
        private volatile bool _RecheckAgain = false;
        private int _Rechecking = 0;

        internal McpTcpSessionHandler(McpTcpSessionHandlerFactory owner, TcpSessionContext session)
        {
            _Owner = owner;
            _Session = session;
            _ConnectionTag = "mcp-tcp-" + session.ConnectionId.ToString("N");

            // With TLS, nothing reaches the client until the handshake is done.
            _Client = owner.Options.Certificate != null ? Stream.Null : session.ClientStream;
        }

        /// <inheritdoc />
        public async Task RunAsync(TcpSessionContext context, CancellationToken token)
        {
            _History.FrontendPath = McpTcpHandshake.Path;
            _Session.State = _History;
            WardenTelemetry.ConnectionOpened(ProtocolEnum.McpTcp);
            CancellationTokenSource closing = CancellationTokenSource.CreateLinkedTokenSource(token);
            _Closing = closing;
            CancellationTokenRegistration drain = _Session.DrainToken.Register(OnDrain);
            CancellationTokenSource? authTimer = null;
            CancellationTokenRegistration authTimeout = default;
            if (_Owner.Options.AuthenticateTimeoutMs > 0)
            {
                authTimer = new CancellationTokenSource(_Owner.Options.AuthenticateTimeoutMs);
                authTimeout = authTimer.Token.Register(OnAuthenticateTimeout);
            }

            try
            {
                X509Certificate2? certificate = _Owner.Options.Certificate;
                if (certificate != null)
                {
                    _Tls = await TcpTls.AuthenticateAsync(_Session.ClientStream, certificate, _Owner.Options.TlsHandshakeTimeoutMs, closing.Token).ConfigureAwait(false);
                    _Client = _Tls;
                }

                await ClientLoopAsync(closing.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception e)
            {
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " failed: " + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                authTimeout.Dispose();
                authTimer?.Dispose();
                drain.Dispose();
                _Owner.Untrack(this);
                Cancel();
                await DetachNodeAsync().ConfigureAwait(false);
                WardenTelemetry.ConnectionClosed(ProtocolEnum.McpTcp);
                closing.Dispose();
                SslStream? tls = _Tls;
                if (tls != null)
                {
                    try
                    {
                        await tls.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        /// <summary>
        /// An authorization version this session depends on moved: recheck the session's credentials in the background
        /// and close the connection after a JSON-RPC error when they no longer authenticate (W13.2). Thread-safe; called
        /// by <see cref="McpTcpSessionHandlerFactory"/>.
        /// </summary>
        public void AuthorizationChanged()
        {
            if (_AuthRequest == null) return;
            if (Interlocked.Exchange(ref _Rechecking, 1) == 1)
            {
                _RecheckAgain = true;
                return;
            }

            _ = Task.Run(RecheckAsync);
        }

        #region Client

        private async Task ClientLoopAsync(CancellationToken token)
        {
            McpTcpFrameReader reader = new McpTcpFrameReader(_Client, McpTcpFramingEnum.Unknown, _Owner.Options.MaxMessageBytes);
            while (true)
            {
                byte[]? body;
                try
                {
                    body = await reader.ReadAsync(token).ConfigureAwait(false);
                }
                catch (McpTcpFramingException e)
                {
                    _Framing = reader.Framing;
                    if (e.TooLarge)
                    {
                        _History.CountCommand(true);
                        WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.ClientError);
                        string limit = _Owner.Options.MaxMessageBytes.ToString(CultureInfo.InvariantCulture);
                        await WriteClientAsync(McpJsonRpc.Error(null, McpErrorCodes.BodyRejected, "The message is larger than DataPlane.McpProtocol.DecisionBodyLimitBytes (" + limit + " bytes)."), token).ConfigureAwait(false);
                    }

                    return;
                }

                if (body == null) return;
                _Framing = reader.Framing;
                if (!await HandleAsync(body, token).ConfigureAwait(false)) return;
                CheckDrain();
            }
        }

        private async Task<bool> HandleAsync(byte[] body, CancellationToken token)
        {
            McpEnvelope envelope;
            Stopwatch classify = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Classify))
            {
                envelope = McpEnvelope.Parse(body);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.McpTcp, RequestStageEnum.Classify, classify.Elapsed.TotalSeconds);
            if (envelope.ParseError)
            {
                _History.CountCommand(true);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.ClientError);
                await WriteClientAsync(McpJsonRpc.Error(null, McpErrorCodes.ParseError, "Parse error: the message is not JSON."), token).ConfigureAwait(false);
                return true;
            }

            if (envelope.Repeated != null)
            {
                _History.CountCommand(true);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.ClientError);
                await WriteClientAsync(McpJsonRpc.Error(envelope.RepeatedId, McpErrorCodes.InvalidRequest, "Invalid request: " + StrictJson.RepeatedMessage(envelope.Repeated)), token).ConfigureAwait(false);
                return true;
            }

            if (envelope.Messages.Count == 0)
            {
                _History.CountCommand(true);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.ClientError);
                await WriteClientAsync(McpJsonRpc.Error(null, McpErrorCodes.InvalidRequest, "Invalid request: the batch is empty."), token).ConfigureAwait(false);
                return true;
            }

            if (_Context == null) return await UnauthenticatedAsync(envelope, token).ConfigureAwait(false);
            await AuthenticatedAsync(envelope, token).ConfigureAwait(false);
            return true;
        }

        private async Task<bool> UnauthenticatedAsync(McpEnvelope envelope, CancellationToken token)
        {
            if (!envelope.IsBatch)
            {
                McpMessage only = envelope.Messages[0];
                if (only.Kind == McpMessageKindEnum.Request && IsHandshake(only)) return await AuthenticateAsync(only, token).ConfigureAwait(false);
            }

            // Nothing reaches a node before warden/authenticate; notifications and responses get no reply.
            List<JsonObject> replies = new List<JsonObject>();
            foreach (McpMessage message in envelope.Messages)
            {
                _History.CountCommand(true);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.Unauthenticated);
                if (message.Kind == McpMessageKindEnum.Invalid)
                {
                    replies.Add(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidRequest, "Invalid request."));
                }
                else if (message.Kind == McpMessageKindEnum.Request && IsHandshake(message))
                {
                    replies.Add(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidRequest, "Invalid request: warden/authenticate cannot be sent in a batch."));
                }
                else if (message.Kind == McpMessageKindEnum.Request)
                {
                    replies.Add(McpJsonRpc.Error(message.Id, McpErrorCodes.AuthenticationFailed, "Authentication required: send warden/authenticate first."));
                }
            }

            await WriteRepliesAsync(replies, envelope.IsBatch, token).ConfigureAwait(false);
            return true;
        }

        private async Task<bool> AuthenticateAsync(McpMessage message, CancellationToken token)
        {
            string? invalid;
            AuthenticationRequest? request = McpTcpHandshake.Build(message.Node?["params"], SourceIp(), _Owner.Options.IsTls, out invalid);
            if (request == null)
            {
                _History.CountCommand(true);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.ClientError);
                await WriteClientAsync(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidParams, invalid ?? "Invalid params."), token).ConfigureAwait(false);
                return true;
            }

            RequestContext context = NewContext(McpTcpHandshake.Method);
            AuthenticationOutcome outcome;
            Stopwatch watch = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Authenticate))
            {
                outcome = await _Owner.Surface.Authentication.AuthenticateAsync(request, context, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.McpTcp, RequestStageEnum.Authenticate, watch.Elapsed.TotalSeconds);
            if (!outcome.Continue || !context.IsAuthenticated)
            {
                _History.CountCommand(true);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.Unauthenticated);
                JsonObject data = new JsonObject();
                data["status"] = outcome.Continue ? 401 : outcome.StatusCode;
                if (outcome.RetryAfterSeconds != null) data["retryAfterSeconds"] = outcome.RetryAfterSeconds.Value;
                string text = !outcome.Continue && !String.IsNullOrEmpty(outcome.Message) ? outcome.Message! : "Authentication failed.";
                await WriteClientAsync(McpJsonRpc.Error(message.Id, McpErrorCodes.AuthenticationFailed, text, data), token).ConfigureAwait(false);
                return true;
            }

            if (String.IsNullOrEmpty(context.TenantId) && !context.IsAdmin)
            {
                _History.CountCommand(true);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.Unauthenticated);
                await WriteClientAsync(McpJsonRpc.Error(message.Id, McpErrorCodes.AuthenticationFailed, "The principal has no tenant."), token).ConfigureAwait(false);
                return true;
            }

            _History.CountCommand(false);
            if (!await ConnectAsync(token).ConfigureAwait(false))
            {
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.BackendError);
                await WriteClientAsync(McpJsonRpc.Error(message.Id, McpErrorCodes.InternalError, "No PepperX node is available; try again later."), token).ConfigureAwait(false);
                return false;
            }

            bool raw = String.IsNullOrEmpty(context.TenantId) && context.IsAdmin && !_Owner.Surface.RequireTenantHeaderForAdmins;
            McpRequestState strict = new McpRequestState();
            strict.Raw = raw;
            RestSurface.Fill(strict, context);
            _Strict = strict;
            _Raw = raw;
            _History.TenantId = context.TenantId;
            _History.UserId = context.UserId;
            _History.PrincipalName = RequestHistoryState.PrincipalNameOf(context);
            _AuthRequest = request;
            _Context = context;
            _Owner.Track(this);

            JsonObject result = new JsonObject();
            result["authenticated"] = true;
            result["tenantGuid"] = context.TenantId;
            result["principalType"] = EnumText.OfNullable(context.Authentication.PrincipalType);
            result["isAdmin"] = context.IsAdmin;
            WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.Success);
            await WriteClientAsync(McpJsonRpc.Result(message.Id, result), token).ConfigureAwait(false);
            return true;
        }

        private async Task AuthenticatedAsync(McpEnvelope envelope, CancellationToken token)
        {
            RequestContext current = _Context!;
            McpRequestState state = new McpRequestState();
            RestSurface.Fill(state, current);
            state.FrontendPath = McpTcpHandshake.Path;
            state.IsBatch = envelope.IsBatch;
            state.Raw = _Raw;
            JsonArray forwarded = new JsonArray();
            List<string> ids = new List<string>();
            HashSet<string> inBody = new HashSet<string>(StringComparer.Ordinal);

            foreach (McpMessage message in envelope.Messages)
            {
                if (message.Kind == McpMessageKindEnum.Response)
                {
                    // A client's answer to a node's request (its keepalive ping) goes back to the node; any other
                    // response has nowhere to go.
                    bool known = false;
                    if (message.IdKey != null)
                    {
                        lock (_Lock)
                        {
                            known = _ServerRequests.Remove(message.IdKey);
                        }
                    }

                    if (known) forwarded.Add(message.Node!.DeepClone());
                    continue;
                }

                if (message.Kind == McpMessageKindEnum.Request && IsHandshake(message))
                {
                    Refuse(state, message, McpErrorCodes.InvalidRequest, "Invalid request: the connection is already authenticated; open a new connection to authenticate as another principal.");
                    continue;
                }

                if (message.Kind == McpMessageKindEnum.Request && message.IdKey != null && (InFlight(message.IdKey) || !inBody.Add(message.IdKey)))
                {
                    Refuse(state, message, McpErrorCodes.InvalidRequest, "Invalid request: a request with this ID is already in flight.");
                    continue;
                }

                McpOutcome outcome = await _Owner.Classifier.ClassifyAsync(message, state, CheckContext(current, message), token).ConfigureAwait(false);
                _History.CountCommand(!outcome.Forward);
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, outcome.Forward ? RequestOutcomeEnum.Success : RequestOutcomeEnum.Denied);
                if (outcome.Forward)
                {
                    forwarded.Add(message.Node!.DeepClone());
                    if (message.IdKey != null)
                    {
                        state.Plans[message.IdKey] = outcome.Plan;
                        ids.Add(message.IdKey);
                    }
                }
                else if (outcome.Reply != null && message.Kind != McpMessageKindEnum.Notification)
                {
                    // A notification gets no reply, even when refused; the refusal is audited.
                    state.Replies.Add(outcome.Reply);
                }
            }

            if (forwarded.Count == 0)
            {
                await WriteRepliesAsync(state.Replies, envelope.IsBatch, token).ConfigureAwait(false);
                return;
            }

            if (ids.Count > 0)
            {
                lock (_Lock)
                {
                    foreach (string id in ids) _Pending[id] = state;
                }
            }

            // Warden's refusals in a batch join the node's reply array; with no request forwarded there is none, so
            // they go now.
            if (state.Replies.Count > 0 && (ids.Count == 0 || !envelope.IsBatch))
            {
                List<JsonObject> now = new List<JsonObject>(state.Replies);
                state.Replies.Clear();
                await WriteRepliesAsync(now, envelope.IsBatch, token).ConfigureAwait(false);
            }

            string json = envelope.IsBatch ? forwarded.ToJsonString() : forwarded[0]!.ToJsonString();
            try
            {
                await WriteNodeAsync(json, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                lock (_Lock)
                {
                    foreach (string id in ids) _Pending.Remove(id);
                }

                throw;
            }
        }

        private void Refuse(McpRequestState state, McpMessage message, int code, string text)
        {
            _History.CountCommand(true);
            WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, RequestOutcomeEnum.ClientError);
            state.Replies.Add(McpJsonRpc.Error(message.Id, code, text));
        }

        private bool InFlight(string idKey)
        {
            lock (_Lock)
            {
                return _Pending.ContainsKey(idKey);
            }
        }

        private static bool IsHandshake(McpMessage message)
        {
            return String.Equals(message.Method, McpTcpHandshake.Method, StringComparison.Ordinal);
        }

        #endregion

        #region Node

        private async Task<bool> ConnectAsync(CancellationToken token)
        {
            TcpOriginConnection origin;
            try
            {
                origin = await _Session.DialOriginAsync(token).ConfigureAwait(false);
            }
            catch (TcpOriginDialException e)
            {
                WardenTelemetry.RecordBackendCall("mcp-tcp", "unavailable");
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " no node: " + e.Reason);
                return false;
            }

            WardenTelemetry.RecordBackendCall("mcp-tcp", "connected");
            _Origin = origin;
            _NodeTask = Task.Run(() => NodeLoopAsync(origin, token), CancellationToken.None);
            return true;
        }

        private async Task NodeLoopAsync(TcpOriginConnection origin, CancellationToken token)
        {
            McpTcpFrameReader reader = new McpTcpFrameReader(origin.Stream, McpTcpFramingEnum.ContentLength, _Owner.Options.MaxReplyBytes);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    byte[]? body;
                    try
                    {
                        body = await reader.ReadAsync(token).ConfigureAwait(false);
                    }
                    catch (McpTcpFramingException e)
                    {
                        _Owner.Logging?.Warn(_Header + _ConnectionTag + " node sent an unusable message: " + e.Message);
                        string reason = e.TooLarge
                            ? "A reply is larger than DataPlane.McpProtocol.ResponseBufferLimitBytes (" + _Owner.Options.MaxReplyBytes.ToString(CultureInfo.InvariantCulture) + " bytes); the connection is closed."
                            : "The node sent a message Warden could not read; the connection is closed.";
                        await WriteClientAsync(McpJsonRpc.Error(null, McpErrorCodes.InternalError, reason), token).ConfigureAwait(false);
                        break;
                    }

                    if (body == null) break;
                    string? outbound;
                    Stopwatch watch = Stopwatch.StartNew();
                    using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteOut))
                    {
                        try
                        {
                            outbound = Outbound(body);
                        }
                        catch (Exception)
                        {
                            WardenTelemetry.RecordRewriteError(ProtocolEnum.McpTcp);
                            throw;
                        }
                    }

                    WardenTelemetry.RecordStage(ProtocolEnum.McpTcp, RequestStageEnum.Rewrite, watch.Elapsed.TotalSeconds);
                    if (outbound != null) await WriteClientTextAsync(outbound, token).ConfigureAwait(false);
                    CheckDrain();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception e)
            {
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " node loop failed: " + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                if (!_Detaching)
                {
                    WardenTelemetry.RecordBackendCall("mcp-tcp", "closed");
                    Cancel();
                }
            }
        }

        /// <summary>
        /// Rewrite one message from the node for the client: a reply by its request's plan, a batch reply joined with
        /// Warden's refusals, and anything else (a server request or notification, or a reply nobody asked for) by the
        /// strictest rules, dropped when it names a container the caller cannot see.
        /// </summary>
        private string? Outbound(byte[] body)
        {
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " dropped a node message that is not JSON");
                return null;
            }

            JsonArray? batch = root as JsonArray;
            if (batch != null)
            {
                McpRequestState? owner = null;
                for (int i = batch.Count - 1; i >= 0; i--)
                {
                    JsonObject? reply = batch[i] as JsonObject;
                    McpRequestState? state = reply == null ? null : Take(McpMessage.KeyOf(reply["id"]));
                    if (state != null)
                    {
                        owner ??= state;
                        _Owner.Replies.Apply(reply!, state);
                        continue;
                    }

                    JsonNode? strict = reply == null ? null : Strict(reply);
                    if (strict == null) batch.RemoveAt(i);
                    else if (!ReferenceEquals(strict, reply)) batch[i] = strict;
                }

                if (owner != null && owner.Replies.Count > 0)
                {
                    foreach (JsonObject refusal in owner.Replies) batch.Add(refusal);
                    owner.Replies.Clear();
                }

                return batch.Count == 0 ? null : batch.ToJsonString(_Write);
            }

            JsonObject? obj = root as JsonObject;
            if (obj == null) return null;
            if (obj.ContainsKey("method"))
            {
                JsonNode? id = obj["id"];
                if (id != null)
                {
                    lock (_Lock)
                    {
                        if (_ServerRequests.Count >= _MaxServerRequests) _ServerRequests.Clear();
                        _ServerRequests.Add(McpMessage.KeyOf(id));
                    }
                }

                JsonNode? passed = Strict(obj);
                return passed?.ToJsonString(_Write);
            }

            McpRequestState? owned = Take(McpMessage.KeyOf(obj["id"]));
            if (owned == null)
            {
                JsonNode? passed = Strict(obj);
                return passed?.ToJsonString(_Write);
            }

            _Owner.Replies.Apply(obj, owned);
            return obj.ToJsonString(_Write);
        }

        private JsonNode? Strict(JsonObject message)
        {
            string json = message.ToJsonString(_Write);
            string? rewritten = _Owner.Replies.RewriteEvent(json, _Strict);
            if (rewritten == null) return null;
            if (ReferenceEquals(rewritten, json)) return message;
            return JsonNode.Parse(rewritten);
        }

        private McpRequestState? Take(string idKey)
        {
            lock (_Lock)
            {
                McpRequestState? state;
                if (_Pending.Remove(idKey, out state)) return state;
            }

            return null;
        }

        #endregion

        #region Authorization

        private async Task RecheckAsync()
        {
            try
            {
                do
                {
                    _RecheckAgain = false;
                    AuthenticationRequest? request = _AuthRequest;
                    RequestContext? current = _Context;
                    CancellationTokenSource? closing = _Closing;
                    if (request == null || current == null || closing == null) return;
                    RequestContext context = NewContext(McpTcpHandshake.Method);
                    AuthenticationOutcome outcome = await _Owner.Surface.Authentication.AuthenticateAsync(request, context, closing.Token).ConfigureAwait(false);
                    if (!outcome.Continue || !context.IsAuthenticated || !String.Equals(context.TenantId, current.TenantId, StringComparison.Ordinal))
                    {
                        await CloseWithErrorAsync("Warden closed the connection: its session or credential is no longer valid.").ConfigureAwait(false);
                        return;
                    }

                    _Context = context;
                }
                while (_RecheckAgain);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception e)
            {
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " recheck failed: " + e.Message);
            }
            finally
            {
                Volatile.Write(ref _Rechecking, 0);
            }
        }

        private RequestContext NewContext(string method)
        {
            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.McpTcp;
            context.Method = method;
            context.RawUrl = McpTcpHandshake.Path;
            context.CorrelationId = _ConnectionTag;
            context.SourceIp = SourceIp();
            return context;
        }

        private RequestContext CheckContext(RequestContext current, McpMessage message)
        {
            RequestContext context = NewContext(message.ToolName ?? message.Method ?? "McpMessage");
            context.TenantId = current.TenantId;
            context.Authentication = current.Authentication;
            context.SourceIp = current.SourceIp;
            return context;
        }

        private string? SourceIp()
        {
            return _Session.ClientEndPoint?.Address.ToString();
        }

        #endregion

        #region Writes

        private Task WriteRepliesAsync(List<JsonObject> replies, bool batch, CancellationToken token)
        {
            if (replies.Count == 0) return Task.CompletedTask;
            if (!batch) return WriteClientAsync(replies[0], token);
            JsonArray array = new JsonArray();
            foreach (JsonObject reply in replies) array.Add(reply);
            return WriteClientTextAsync(array.ToJsonString(_Write), token);
        }

        private Task WriteClientAsync(JsonObject message, CancellationToken token)
        {
            return WriteClientTextAsync(message.ToJsonString(_Write), token);
        }

        private async Task WriteClientTextAsync(string json, CancellationToken token)
        {
            byte[] frame = McpTcpFraming.Encode(json, _Framing);
            await _ClientWriteGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _Client.WriteAsync(frame, token).ConfigureAwait(false);
                await _Client.FlushAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _ClientWriteGate.Release();
            }
        }

        private async Task WriteNodeAsync(string json, CancellationToken token)
        {
            TcpOriginConnection? origin = _Origin;
            if (origin == null) throw new IOException("The node connection is closed.");
            byte[] frame = McpTcpFraming.Encode(json, McpTcpFramingEnum.ContentLength);
            await _NodeWriteGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await origin.Stream.WriteAsync(frame, token).ConfigureAwait(false);
                await origin.Stream.FlushAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _NodeWriteGate.Release();
            }
        }

        private async Task CloseWithErrorAsync(string message)
        {
            try
            {
                using (CancellationTokenSource limit = new CancellationTokenSource(2000))
                {
                    await WriteClientAsync(McpJsonRpc.Error(null, McpErrorCodes.AuthenticationFailed, message), limit.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
            }

            Cancel();
        }

        #endregion

        #region Lifetime

        private async Task DetachNodeAsync()
        {
            TcpOriginConnection? origin = _Origin;
            Task? loop = _NodeTask;
            if (origin == null && loop == null) return;
            _Detaching = true;
            _Origin = null;
            _NodeTask = null;
            origin?.Dispose();
            if (loop != null)
            {
                try
                {
                    await loop.ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            lock (_Lock)
            {
                _Pending.Clear();
                _ServerRequests.Clear();
            }
        }

        private void OnDrain()
        {
            _Draining = true;
            CheckDrain();
        }

        private void OnAuthenticateTimeout()
        {
            if (_Context == null) Cancel();
        }

        private void CheckDrain()
        {
            if (!_Draining) return;
            bool idle;
            lock (_Lock)
            {
                idle = _Pending.Count == 0;
            }

            if (idle) Cancel();
        }

        private void Cancel()
        {
            try
            {
                _Closing?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        #endregion
    }
}
