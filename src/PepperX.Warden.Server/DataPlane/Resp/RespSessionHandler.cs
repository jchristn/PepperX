namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Security;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// Serves one RESP connection (W12): answers <c>AUTH</c>, <c>HELLO</c>, <c>PING</c>, <c>QUIT</c>, and <c>RESET</c>
    /// before authentication and refuses everything else with <c>-NOAUTH</c>; authenticates with W4 (Q8); dials one
    /// node connection after authentication; then parses (P4), classifies (P3), and authorizes (W5) every command,
    /// rewrites container selection (<c>SELECT n</c> to <c>PEPPERX.SELECT &lt;backend&gt;</c>, P1) and pub/sub names
    /// (a per-tenant prefix both ways), answers node-wide commands for tenants itself (D16), and relays replies in
    /// client order with its own replies interleaved. Denials are <c>-NOPERM</c> and audited. Authorization changes
    /// recheck the session and close it with an error when it is no longer valid (W12.7). Script commands are forwarded
    /// only after the node confirmed the principal's rules for the commands inside them.
    /// <para>
    /// What Warden knows about the node connection (container, <c>MULTI</c>, subscriptions, RESP version) decides what it
    /// allows, so it changes only when the node has answered the command that changes it, and nothing else is forwarded
    /// before that answer. An answer that leaves the state in doubt closes the connection. A tenant's node connection is
    /// never on a container of the node itself: until one of the tenant's containers is selected it is on a name that no
    /// container has.
    /// </para>
    /// <para>
    /// Two tasks run per connection: the client loop (reads, decides, writes to the node) and the node loop (reads
    /// replies, writes to the client). The reply order queue and the client output buffer are shared under one lock;
    /// client writes are serialized by a gate. Created per connection by <see cref="RespSessionHandlerFactory"/>.
    /// </para>
    /// </summary>
    public sealed class RespSessionHandler : ITcpSessionHandler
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

        private const string _Header = "[RespSessionHandler] ";
        private const int _Channels = 0;
        private const int _Patterns = 1;
        private const int _Shards = 2;
        private const int _MaxAnswerLength = 128;
        private const int _ReadAheadAfterMs = 1000;
        private const string _Accepted = "+OK";

        // Scripts of one connection that the node may hold at a time, because it runs them even when a rule changed since.
        private const int _MaxScripts = 8;
        private const int _DenialsWaitMs = 2000;
        private const string _NotConfirmed = "the node did not confirm the rules for commands inside scripts";

        private static readonly byte[] _Ok = Encoding.ASCII.GetBytes("+OK\r\n");
        private static readonly byte[] _Pong = Encoding.ASCII.GetBytes("+PONG\r\n");
        private static readonly byte[] _ResetReply = Encoding.ASCII.GetBytes("+RESET\r\n");
        private static readonly byte[] _NoAuth = RespWire.Error("NOAUTH Authentication required.");
        private static readonly byte[] _HelloNoAuth = RespWire.Error("NOAUTH HELLO must be called with the client already authenticated, otherwise the HELLO <proto> AUTH <user> <pass> option can be used to authenticate the client and select the RESP protocol version at the same time");
        private static readonly byte[] _ExecAbort = RespWire.Error("EXECABORT Transaction discarded because of previous errors.");
        private static readonly byte[] _NotInMulti = RespWire.Error("ERR Command not allowed inside a transaction through Warden");
        private static readonly byte[] _WrongPass = RespWire.Error("WRONGPASS invalid username-password pair or user is disabled.");
        private static readonly byte[] _NoContainer = RespWire.Error("NOPERM no container is selected on this connection; SELECT a database first");
        private static readonly byte[] _SnapshotReadOnly = RespWire.Error("READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.");
        private static readonly byte[] _SnapshotNoScripts = RespWire.Error("ERR scripts are not available in a snapshot session");
        private static readonly byte[] _SnapshotInMulti = RespWire.Error("ERR PEPPERX.SNAPSHOT.SELECT is not allowed in a transaction");
        private static readonly byte[] _HelloCommand = Encoding.ASCII.GetBytes("HELLO");
        private static readonly byte[] _SetNameOption = Encoding.ASCII.GetBytes("SETNAME");
        private static readonly byte[] _PubSubCommand = Encoding.ASCII.GetBytes("PUBSUB");
        private static readonly byte[] _Star = Encoding.ASCII.GetBytes("*");
        private static readonly byte[] _DiscardCommand = Encoding.ASCII.GetBytes("*1\r\n$7\r\nDISCARD\r\n");
        private static readonly byte[] _MultiName = Encoding.ASCII.GetBytes("MULTI");
        private static readonly OperationScope _TransactionScope = new OperationScope("Resp:MULTI", ResourceTypeEnum.Object, OperationTypeEnum.Update, OperationGateEnum.Authorized, false, false, "container", true);

        private readonly RespSessionHandlerFactory _Owner;
        private readonly TcpSessionContext _Session;
        private Stream _Client;
        private SslStream? _Tls = null;
        private readonly string _ConnectionTag;
        private readonly string? _ClientAddress;
        private readonly object _Lock = new object();
        private readonly RespReplyQueue _Replies = new RespReplyQueue();
        private readonly SemaphoreSlim _ClientWriteGate = new SemaphoreSlim(1, 1);
        private readonly RespOutputBuffer _BackendOut = new RespOutputBuffer();
        private readonly HashSet<OperationScope> _Permits = new HashSet<OperationScope>(ReferenceEqualityComparer.Instance);
        private readonly RespSubscriptions _Subscriptions = new RespSubscriptions();
        private readonly Dictionary<OperationScope, byte[]> _QueuedScripts = new Dictionary<OperationScope, byte[]>(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<OperationScope, byte[]> _QueuedScopes = new Dictionary<OperationScope, byte[]>(ReferenceEqualityComparer.Instance);
        private readonly Queue<RespScriptRecord> _QueuedRecords = new Queue<RespScriptRecord>();
        private readonly DateTime _ConnectedUtc = DateTime.UtcNow;

        private RespOutputBuffer _Out = new RespOutputBuffer();
        private RespOutputBuffer _Spare = new RespOutputBuffer();
        private RequestHistoryState _History = new RequestHistoryState();
        private CancellationTokenSource? _Closing = null;
        private TcpOriginConnection? _Origin = null;
        private Task? _BackendTask = null;
        private TaskCompletionSource? _IdleWaiter = null;
        private TaskCompletionSource<string>? _StateWaiter = null;

        // Commands that were read are not all forwarded or answered yet, so a drain must not end the connection.
        private volatile bool _Handling = false;
        private TaskCompletionSource<string>? _SettledWaiter = null;
        private int _Unconfirmed = 0;
        private TaskCompletionSource<string>? _ScriptWaiter = null;
        private int _Scripts = 0;
        private volatile bool _Unfit = false;
        private Task<int>? _ReadAhead = null;
        private byte[] _Ahead = Array.Empty<byte>();
        private Task<int>? _Pending = null;
        private byte[] _PendingBuffer = Array.Empty<byte>();
        private TaskCompletionSource<bool>? _ContextWaiter = null;
        private TaskCompletionSource? _DenialsWaiter = null;
        private RespScriptPolicy? _ConfirmedPolicy = null;
        private RespScriptRecord? _DenialsDue = null;
        private RespScriptRecord? _DenialsAfterExec = null;
        private int _DenialsOutstanding = 0;
        private volatile bool _ClientGone = false;
        private volatile RequestContext? _Context = null;
        private volatile AuthenticationRequest? _AuthRequest = null;
        private volatile bool _IsSystemAdmin = false;
        private volatile bool _Detaching = false;
        private volatile bool _Draining = false;
        private RespChannelPrefix? _Prefix = null;
        private RespContainerTarget? _Target = null;

        // The container whose snapshot the node connection reads (PEPPERX.SNAPSHOT.SELECT), or null outside a snapshot session.
        private RespContainerTarget? _SnapshotTarget = null;
        private int _SelectedIndex = 0;
        private int _AuthzEpoch = 0;
        private int _PermitEpoch = 0;
        private int _Rechecking = 0;
        private volatile bool _RecheckAgain = false;
        private bool _ClientResp3 = false;
        private bool _Resp3 = false;
        private bool _InMulti = false;
        private bool _MultiDirty = false;
        private bool _Denied = false;
        private bool _Throttled = false;
        private string? _ThrottleKey = null;
        private RequestContext? _ThrottleKeyOwner = null;
        private long _BackendClientId = 0;
        private long _CommandCount = 0;
        private DateTime _LastCommandUtc = DateTime.UtcNow;
        private byte[] _LastCommand = Array.Empty<byte>();
        private string _ClientName = String.Empty;
        private string _LibraryName = String.Empty;
        private string _LibraryVersion = String.Empty;

        internal RespSessionHandler(RespSessionHandlerFactory owner, TcpSessionContext session)
        {
            _Owner = owner;
            _Session = session;
            _ConnectionTag = "resp-" + session.ConnectionId.ToString("N");
            _ClientAddress = session.ClientEndPoint?.Address.ToString();

            // With TLS, nothing reaches the client until the handshake is done.
            _Client = owner.Options.Certificate != null ? Stream.Null : session.ClientStream;
        }

        /// <inheritdoc />
        public async Task RunAsync(TcpSessionContext context, CancellationToken token)
        {
            _History.FrontendPath = "/resp";
            _Session.State = _History;
            WardenTelemetry.ConnectionOpened(ProtocolEnum.Resp);
            CancellationTokenSource closing = CancellationTokenSource.CreateLinkedTokenSource(token);
            _Closing = closing;
            CancellationTokenRegistration drain = _Session.DrainToken.Register(OnDrain);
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
                await ForgetQueuedScriptsAsync("in MULTI; the connection ended first", CancellationToken.None).ConfigureAwait(false);
                await CollectLastDenialsAsync().ConfigureAwait(false);
                drain.Dispose();
                _Owner.Untrack(this);
                Cancel();
                await DetachBackendAsync().ConfigureAwait(false);
                WardenTelemetry.ConnectionClosed(ProtocolEnum.Resp);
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
        /// An authorization version this session depends on moved: drop cached permits and recheck the session's
        /// credentials in the background, closing the connection with an error reply when they no longer authenticate.
        /// Thread-safe; called by <see cref="RespSessionHandlerFactory"/>.
        /// </summary>
        public void AuthorizationChanged()
        {
            Interlocked.Increment(ref _AuthzEpoch);
            if (_AuthRequest == null) return;
            if (Interlocked.Exchange(ref _Rechecking, 1) == 1)
            {
                _RecheckAgain = true;
                return;
            }

            _ = Task.Run(RecheckAsync);
        }

        #region Client-Loop

        private async Task ClientLoopAsync(CancellationToken token)
        {
            byte[] buffer = new byte[16384];
            int filled = 0;
            long needed = 0;
            while (true)
            {
                if (filled == buffer.Length || needed > buffer.Length)
                {
                    long size = Math.Max(needed, (long)buffer.Length * 2);
                    if (size > _Owner.Options.MaxRequestBytes)
                    {
                        EnqueueLocal(RespWire.Error("ERR Protocol error: request is larger than this server accepts"));
                        await WaitIdleAsync(token).ConfigureAwait(false);
                        await FlushClientAsync(token).ConfigureAwait(false);
                        return;
                    }

                    byte[] grown = new byte[size];
                    Buffer.BlockCopy(buffer, 0, grown, 0, filled);
                    buffer = grown;
                }

                int read;
                Task<int>? ahead = _ReadAhead;
                Task<int>? pending = _Pending;
                if (ahead != null)
                {
                    read = await ahead.ConfigureAwait(false);
                    _ReadAhead = null;
                    if (read < 0) return;
                    if (filled + read > buffer.Length) Array.Resize(ref buffer, filled + read);
                    Buffer.BlockCopy(_Ahead, 0, buffer, filled, read);
                    if (read == 0) continue;
                }
                else if (pending != null)
                {
                    read = await pending.ConfigureAwait(false);
                    _Pending = null;
                    if (filled + read > buffer.Length) Array.Resize(ref buffer, filled + read);
                    Buffer.BlockCopy(_PendingBuffer, 0, buffer, filled, read);
                }
                else
                {
                    read = await _Client.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), token).ConfigureAwait(false);
                }

                if (read == 0) return;
                filled += read;
                needed = 0;
                int offset = 0;
                bool keep = true;
                _Handling = true;
                while (offset < filled)
                {
                    List<byte[]> args;
                    int consumed;
                    long need;
                    string? error;
                    RespParseStatusEnum status = RespRequestParser.TryParse(new ReadOnlySpan<byte>(buffer, offset, filled - offset), out args, out consumed, out need, out error);
                    if (status == RespParseStatusEnum.Incomplete)
                    {
                        needed = need;
                        break;
                    }

                    if (status == RespParseStatusEnum.Error)
                    {
                        EnqueueLocal(RespWire.Error("ERR " + (error ?? "Protocol error")));
                        keep = false;
                        break;
                    }

                    ReadOnlyMemory<byte> raw = new ReadOnlyMemory<byte>(buffer, offset, consumed);
                    offset += consumed;
                    if (!RespWire.IsPlainCommand(raw.Span, args)) raw = RespWire.Command(args);
                    if (args.Count == 0) continue;
                    keep = await HandleAsync(args, raw, token).ConfigureAwait(false);
                    if (!keep) break;
                }

                if (offset > 0)
                {
                    Buffer.BlockCopy(buffer, offset, buffer, 0, filled - offset);
                    filled -= offset;
                }

                AppendDenials();
                await FlushBackendAsync(token).ConfigureAwait(false);
                if (!keep)
                {
                    await WaitIdleAsync(token).ConfigureAwait(false);
                    await FlushClientAsync(token).ConfigureAwait(false);
                    return;
                }

                await FlushClientAsync(token).ConfigureAwait(false);
                _Handling = false;
                CheckDrain();
            }
        }

        private async ValueTask<bool> HandleAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            _CommandCount++;
            _LastCommandUtc = DateTime.UtcNow;
            _LastCommand = args[0];
            _Denied = false;
            bool keep = _Context == null
                ? await UnauthenticatedAsync(args, token).ConfigureAwait(false)
                : await AuthenticatedAsync(args, raw, token).ConfigureAwait(false);
            _History.CountCommand(_Denied);
            await WaitForAuditAsync(_Context, token).ConfigureAwait(false);
            return keep;
        }

        private async ValueTask<bool> UnauthenticatedAsync(List<byte[]> args, CancellationToken token)
        {
            byte[] name = args[0];
            if (RespAscii.Is(name, "auth")) return await AuthCommandAsync(args, token).ConfigureAwait(false);
            if (RespAscii.Is(name, "hello")) return await HelloAsync(args, token).ConfigureAwait(false);
            if (RespAscii.Is(name, "ping"))
            {
                if (args.Count > 2) EnqueueLocal(WrongArity("ping"));
                else if (args.Count == 2) EnqueueLocal(Bulk(args[1]));
                else EnqueueLocal(_Pong);
                return true;
            }

            if (RespAscii.Is(name, "quit"))
            {
                EnqueueLocal(_Ok);
                return false;
            }

            if (RespAscii.Is(name, "reset"))
            {
                if (args.Count != 1)
                {
                    EnqueueLocal(WrongArity("reset"));
                    return true;
                }

                _ClientResp3 = false;
                _Resp3 = false;
                EnqueueLocal(_ResetReply);
                return true;
            }

            _Denied = true;
            WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Unauthenticated);
            EnqueueLocal(_NoAuth);
            return true;
        }

        private async ValueTask<bool> AuthenticatedAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            byte[] name = args[0];
            if (!GoesAhead(args)) await SettleAsync(token).ConfigureAwait(false);
            if (RespAscii.Is(name, "quit"))
            {
                EnqueueLocal(_Ok);
                return false;
            }

            if (RespAscii.Is(name, "reset"))
            {
                if (args.Count != 1)
                {
                    if (_InMulti) _MultiDirty = true;
                    EnqueueLocal(WrongArity("reset"));
                    return true;
                }

                await ResetAsync(token).ConfigureAwait(false);
                return true;
            }

            if (_InMulti && _Target != null && KeepsDatabase(args))
            {
                WriteSelect(_Target.BackendName);
                Enqueue(RespReplyActionEnum.Relay, 1, 0);
                return true;
            }

            if (_InMulti && _Prefix != null && RespAscii.Is(name, "pepperx.snapshot.select") && args.Count == 3)
            {
                _MultiDirty = true;
                EnqueueLocal(_SnapshotInMulti);
                return true;
            }

            if (_SnapshotTarget != null && (RespAscii.Is(name, "multi") || RespAscii.Is(name, "watch")))
            {
                // The node refuses them in a snapshot session too; answered here, Warden's view of MULTI does not run ahead.
                EnqueueLocal(RespWire.Error("ERR " + RespAscii.Text(name).ToUpperInvariant() + " is not available in a snapshot session"));
                return true;
            }

            if (_SnapshotTarget != null && RespCommandClassifier.IsScript(name))
            {
                EnqueueLocal(_SnapshotNoScripts);
                return true;
            }

            if (_InMulti && RefusedInMulti(args))
            {
                _MultiDirty = true;
                EnqueueLocal(_NotInMulti);
                return true;
            }

            if (RespAscii.Is(name, "auth")) return await AuthCommandAsync(args, token).ConfigureAwait(false);
            if (RespAscii.Is(name, "hello")) return await HelloAsync(args, token).ConfigureAwait(false);
            if (RespAscii.Is(name, "multi")) return await MultiAsync(args, raw, token).ConfigureAwait(false);
            if (RespAscii.Is(name, "exec")) return await ExecAsync(args, raw, token).ConfigureAwait(false);
            if (RespAscii.Is(name, "discard")) return await DiscardAsync(args, raw, token).ConfigureAwait(false);

            int kind = SubscribeKind(name);
            if (kind >= 0) return await SubscribeAsync(kind, args, raw, token).ConfigureAwait(false);
            kind = UnsubscribeKind(name);
            if (kind >= 0) return await UnsubscribeAsync(kind, args, raw, token).ConfigureAwait(false);

            if (RespCommandClassifier.IsScript(name)) return await ScriptAsync(args, raw, token).ConfigureAwait(false);

            bool tenantMode = _Prefix != null;
            if (tenantMode)
            {
                if (RespAscii.Is(name, "select")) return await SelectIndexAsync(args, token).ConfigureAwait(false);
                if (RespAscii.Is(name, "pepperx.select")) return await SelectNameAsync(args, token).ConfigureAwait(false);
                if (RespAscii.Is(name, "pepperx.snapshot.select")) return await SelectSnapshotAsync(args, raw, token).ConfigureAwait(false);
                if (RespAscii.Is(name, "publish") || RespAscii.Is(name, "spublish")) return await PublishAsync(args, raw, token).ConfigureAwait(false);
                if (RespAscii.Is(name, "pubsub")) return await PubSubAsync(args, raw, token).ConfigureAwait(false);
                if (!_IsSystemAdmin)
                {
                    if (RespAscii.Is(name, "info"))
                    {
                        TenantInfo(args);
                        return true;
                    }

                    if (RespAscii.Is(name, "config") && args.Count >= 2 && RespAscii.Is(args[1], "get"))
                    {
                        TenantConfigGet(args);
                        return true;
                    }

                    if (RespAscii.Is(name, "client") && args.Count >= 2 && (RespAscii.Is(args[1], "list") || RespAscii.Is(args[1], "info")))
                    {
                        TenantClient(args);
                        return true;
                    }
                }

                // Commands that name another database by number reach PepperX's global RespDatabaseIndex, not the
                // tenant's indexes (W7.5), so they could read or write another tenant's container (W12.4). PepperX has
                // no by-name form of them to rewrite to, so they are refused for every tenant connection.
                if (RespAscii.Is(name, "copy") && HasDatabaseOption(args))
                {
                    DenyLocal(RespCommandClassifier.Classify(args), name, "COPY with DB", "NOPERM COPY ... DB is not available through Warden");
                    return true;
                }

                if (RespAscii.Is(name, "move"))
                {
                    DenyLocal(RespCommandClassifier.Classify(args), name, "MOVE", "NOPERM MOVE is not available through Warden");
                    return true;
                }
            }

            if (RespAscii.Is(name, "client") && args.Count >= 3)
            {
                if (RespAscii.Is(args[1], "setname") && args.Count == 3) _ClientName = RespAscii.Text(args[2]);
                else if (RespAscii.Is(args[1], "setinfo") && args.Count == 4 && RespAscii.Is(args[2], "lib-name")) _LibraryName = RespAscii.Text(args[3]);
                else if (RespAscii.Is(args[1], "setinfo") && args.Count == 4 && RespAscii.Is(args[2], "lib-ver")) _LibraryVersion = RespAscii.Text(args[3]);
            }

            return await GenericAsync(args, raw, token).ConfigureAwait(false);
        }

        private async ValueTask<bool> GenericAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            OperationScope scope = RespCommandClassifier.Classify(args);
            string? resourceId = null;
            if (_Prefix != null && scope.ResourceParameter != null)
            {
                RespContainerTarget? target = _Target;
                if (target == null)
                {
                    await SettleAsync(token).ConfigureAwait(false);
                    DenyLocal(scope, args[0], "no container selected", null);
                    return true;
                }

                resourceId = target.ResourceId;
                RespContainerTarget? snapshot = _SnapshotTarget;
                if (snapshot != null && scope.IsMapped && (scope.ResourceType == ResourceTypeEnum.Object || scope.ResourceType == ResourceTypeEnum.SearchIndex))
                {
                    // In a snapshot session (PEPPERX.SNAPSHOT.SELECT) reads come from the snapshot's container: SnapshotContent:Read
                    // there. Writes are refused, as the node refuses them.
                    if (scope.OperationType != OperationTypeEnum.Read)
                    {
                        await SettleAsync(token).ConfigureAwait(false);
                        EnqueueLocal(_SnapshotReadOnly);
                        return true;
                    }

                    scope = OperationScopeMap.RespSnapshotRead;
                    resourceId = snapshot.ResourceId;
                }
            }

            if (!await AuthorizeAsync(scope, resourceId, args[0], true, token).ConfigureAwait(false))
            {
                await SettleAsync(token).ConfigureAwait(false);
                Denied(scope, args[0]);
                return true;
            }

            if (_InMulti) _QueuedScopes[scope] = args[0];
            Forward(raw, RespReplyActionEnum.Relay, 1);
            return true;
        }

        #endregion

        #region Authentication

        private async ValueTask<bool> AuthCommandAsync(List<byte[]> args, CancellationToken token)
        {
            if (args.Count < 2 || args.Count > 3)
            {
                EnqueueLocal(WrongArity("auth"));
                return true;
            }

            string? user = args.Count == 3 ? RespAscii.Text(args[1]) : null;
            string password = RespAscii.Text(args.Count == 3 ? args[2] : args[1]);
            byte[]? failure = await AuthenticateAsync(user, password, token).ConfigureAwait(false);
            if (failure != null)
            {
                _Denied = true;
                EnqueueLocal(failure);
                return true;
            }

            if (_Origin == null && !await ConnectAsync(token).ConfigureAwait(false)) return false;
            EnqueueLocal(_Ok);
            return true;
        }

        private async ValueTask<bool> HelloAsync(List<byte[]> args, CancellationToken token)
        {
            int protocol = 0;
            string? user = null;
            string? password = null;
            byte[]? setName = null;
            if (args.Count > 1)
            {
                long version;
                if (!RespAscii.TryParseInt64(args[1], out version))
                {
                    EnqueueLocal(RespWire.Error("ERR Protocol version is not an integer or out of range"));
                    return true;
                }

                if (version < 2 || version > 3)
                {
                    EnqueueLocal(RespWire.Error("NOPROTO unsupported protocol version"));
                    return true;
                }

                protocol = (int)version;
                for (int i = 2; i < args.Count; i++)
                {
                    int remaining = args.Count - i - 1;
                    if (RespAscii.Is(args[i], "auth") && remaining >= 2)
                    {
                        user = RespAscii.Text(args[i + 1]);
                        password = RespAscii.Text(args[i + 2]);
                        i += 2;
                    }
                    else if (RespAscii.Is(args[i], "setname") && remaining >= 1)
                    {
                        setName = args[i + 1];
                        i += 1;
                    }
                    else
                    {
                        EnqueueLocal(RespWire.Error("ERR Syntax error in HELLO option '" + RespAscii.Text(args[i]) + "'"));
                        return true;
                    }
                }
            }

            if (password != null)
            {
                byte[]? failure = await AuthenticateAsync(user, password, token).ConfigureAwait(false);
                if (failure != null)
                {
                    _Denied = true;
                    EnqueueLocal(failure);
                    return true;
                }

                if (_Origin == null && !await ConnectAsync(token).ConfigureAwait(false)) return false;
            }
            else if (_Context == null)
            {
                _Denied = true;
                EnqueueLocal(_HelloNoAuth);
                return true;
            }

            // In the protocol that the script was sent in.
            AppendDenials();
            List<byte[]> parts = new List<byte[]> { _HelloCommand };
            if (protocol != 0) parts.Add(args[1]);
            if (setName != null)
            {
                parts.Add(_SetNameOption);
                parts.Add(setName);
            }

            RespWire.WriteCommand(_BackendOut, parts);
            string answer = await StateAsync(RespReplyActionEnum.Hello, 1, protocol, token).ConfigureAwait(false);
            if (IsError(answer)) return true;
            if (!answer.StartsWith('%') && !answer.StartsWith('*')) return Doubt("HELLO", answer);
            if (protocol != 0) _ClientResp3 = protocol == 3;
            if (setName != null) _ClientName = RespAscii.Text(setName);
            return true;
        }

        private async Task<byte[]?> AuthenticateAsync(string? user, string password, CancellationToken token)
        {
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = ProtocolEnum.Resp;
            request.Method = "AUTH";
            request.Path = "/resp";
            request.SourceIp = _ClientAddress;
            request.IsTls = _Owner.Options.IsTls;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (user == null || String.Equals(user, "default", StringComparison.Ordinal))
            {
                headers["Authorization"] = "Bearer " + password;
            }
            else
            {
                headers["x-access-key"] = user;
                headers["x-secret-key"] = password;
            }

            request.Headers = headers;
            RequestContext context = NewContext("AUTH");
            AuthenticationOutcome outcome = await _Owner.Authentication.AuthenticateAsync(request, context, token).ConfigureAwait(false);
            if (!outcome.Continue || !context.IsAuthenticated)
            {
                WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Unauthenticated);
                if (outcome.StatusCode == 429 && outcome.Message == AuthenticationService.ThrottledMessage) return RespWire.Error("ERR too many refused requests; try again in " + outcome.RetryAfterSeconds + " seconds");
                if (outcome.StatusCode == 429) return RespWire.Error("WRONGPASS too many failed authentication attempts; try again later");
                if (outcome.StatusCode == 400) return RespWire.Error("ERR " + (outcome.Message ?? "Invalid authentication request."));
                return _WrongPass;
            }

            if (context.TenantId == null && !context.IsAdmin) return RespWire.Error("ERR the principal has no tenant");
            RequestContext? current = _Context;
            if (current != null && !String.Equals(current.TenantId, context.TenantId, StringComparison.Ordinal))
            {
                return RespWire.Error("ERR AUTH cannot change the tenant of a connection; open a new connection");
            }

            // Refusals inside scripts sent so far belong to the principal that sent them.
            AppendDenials();
            _Context = context;
            _AuthRequest = request;
            _IsSystemAdmin = context.IsAdmin;
            if (current == null) _Prefix = context.TenantId != null ? new RespChannelPrefix(context.TenantId) : null;
            RequestHistoryState history = _History;
            history.TenantId = context.TenantId;
            history.UserId = context.UserId;
            history.PrincipalName = RequestHistoryState.PrincipalNameOf(context);
            Interlocked.Increment(ref _AuthzEpoch);
            _Owner.Track(this);
            return null;
        }

        private async Task<bool> ConnectAsync(CancellationToken token)
        {
            TcpOriginConnection origin;
            try
            {
                origin = await _Session.DialOriginAsync(token).ConfigureAwait(false);
            }
            catch (TcpOriginDialException e)
            {
                WardenTelemetry.RecordBackendCall("resp", "unavailable");
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " no node: " + e.Reason);
                EnqueueLocal(RespWire.Error("ERR no PepperX node is available; try again later"));
                return false;
            }

            WardenTelemetry.RecordBackendCall("resp", "connected");
            _ConfirmedPolicy = null;
            _Origin = origin;
            TaskCompletionSource answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _BackendTask = Task.Run(() => BackendLoopAsync(origin, answered, token));
            if (_Prefix != null)
            {
                // A new node connection is on the node's own database 0. Without a container for the tenant it must not stay
                // there, so it goes to a name of its own that no container has, and nothing is forwarded before the answer.
                RespContainerTarget? target = await ResolveAsync(0, null, token).ConfigureAwait(false);
                _ = WatchFirstAnswerAsync(origin, answered.Task, token);
                WriteSelect(target != null ? target.BackendName : "wdn-none-" + Guid.NewGuid().ToString("N"));
                string answer = await StateAsync(RespReplyActionEnum.StateQuiet, 1, 0, token).ConfigureAwait(false);
                if (answer != _Accepted)
                {
                    EnqueueLocal(RespWire.Error("ERR the PepperX node did not select a container; try again later"));
                    return Doubt("the first PEPPERX.SELECT", answer);
                }

                SetTarget(target, 0);
            }
            else
            {
                _ = WatchFirstAnswerAsync(origin, answered.Task, token);
            }

            Enqueue(RespReplyActionEnum.ClientId, 1, 0);
            _BackendOut.Append("*2\r\n$6\r\nCLIENT\r\n$2\r\nID\r\n"u8);
            return true;
        }

        // A node can take the connection and then say nothing, for example when it does not expect the PROXY header or waits for
        // one that Warden does not send. The client would wait for ever, and nothing would say why.
        private async Task WatchFirstAnswerAsync(TcpOriginConnection origin, Task answered, CancellationToken token)
        {
            int limit = _Owner.Options.NodeAnswerTimeoutMs;
            try
            {
                await answered.WaitAsync(TimeSpan.FromMilliseconds(limit), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (TimeoutException)
            {
                if (!ReferenceEquals(_Origin, origin)) return;
                WardenTelemetry.RecordBackendCall("resp", "unavailable");
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " closing: the node took the connection but did not answer within " + limit + " ms; check that backend.proxyProtocol matches the node's Resp.ProxyProtocol.Enabled");
                await CloseWithErrorAsync("ERR the PepperX node did not answer; try again later").ConfigureAwait(false);
            }
        }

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
                    RequestContext context = NewContext("AUTH");
                    AuthenticationOutcome outcome = await _Owner.Authentication.RecheckAsync(request, context, closing.Token).ConfigureAwait(false);
                    if (!outcome.Continue || !context.IsAuthenticated || !String.Equals(context.TenantId, current.TenantId, StringComparison.Ordinal))
                    {
                        if (ReferenceEquals(_AuthRequest, request)) await CloseWithErrorAsync("ERR Warden closed the connection: its session or credential is no longer valid").ConfigureAwait(false);
                        return;
                    }

                    if (ReferenceEquals(_AuthRequest, request))
                    {
                        _Context = context;
                        _IsSystemAdmin = context.IsAdmin;
                    }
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

        private async Task ResetAsync(CancellationToken token)
        {
            AppendDenials();
            await FlushBackendAsync(token).ConfigureAwait(false);
            await WaitIdleAsync(token).ConfigureAwait(false);
            await DetachBackendAsync().ConfigureAwait(false);
            _Owner.Untrack(this);
            _Context = null;
            _AuthRequest = null;
            _IsSystemAdmin = false;
            _Prefix = null;
            _Target = null;
            _SnapshotTarget = null;
            _SelectedIndex = 0;
            _InMulti = false;
            _MultiDirty = false;
            _QueuedScopes.Clear();
            _ClientResp3 = false;
            _Resp3 = false;
            _ClientName = String.Empty;
            lock (_Lock)
            {
                _Subscriptions.Clear();
            }

            _Permits.Clear();
            _ConfirmedPolicy = null;
            await ForgetQueuedScriptsAsync("in MULTI; discarded", token).ConfigureAwait(false);
            EnqueueLocal(_ResetReply);
        }

        #endregion

        #region Authorization

        private async ValueTask<bool> AuthorizeAsync(OperationScope scope, string? resourceId, byte[] name, bool cache, CancellationToken token)
        {
            int epoch = Volatile.Read(ref _AuthzEpoch);
            if (epoch != _PermitEpoch)
            {
                _Permits.Clear();
                _PermitEpoch = epoch;
            }

            // While the caller is throttled, nothing it sends runs on an earlier permit.
            if (cache && _Permits.Contains(scope) && !IsThrottled()) return true;
            RequestContext check = CheckContext(name);
            AuthorizationDecision decision = await _Owner.Authorization.AuthorizeAsync(check, scope, resourceId, token).ConfigureAwait(false);
            _Throttled = decision.IsThrottled;
            if (!decision.IsPermitted) return false;
            if (cache && epoch == Volatile.Read(ref _AuthzEpoch)) _Permits.Add(scope);
            return true;
        }

        private bool IsThrottled()
        {
            AuditService? audit = _Owner.Audit;
            if (audit == null || !audit.IsThrottling) return false;
            RequestContext? current = _Context;
            if (current == null) return true;
            if (_ThrottleKey == null || !ReferenceEquals(_ThrottleKeyOwner, current))
            {
                _ThrottleKey = AuditService.ThrottleKey(current);
                _ThrottleKeyOwner = current;
            }

            return audit.IsThrottled(_ThrottleKey);
        }

        private void Denied(OperationScope scope, byte[] name)
        {
            _Denied = true;
            if (_InMulti) _MultiDirty = true;
            WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Denied);
            string display = RespAscii.Display(name);
            if (_Throttled)
            {
                _Throttled = false;
                EnqueueLocal(RespWire.Error("ERR too many refused requests; try again later"));
                return;
            }

            string message = scope.IsMapped
                ? "NOPERM this principal has no permission to run '" + display + "' (" + scope.RequestType + " needs " + scope.RequiredPermission() + ")"
                : "NOPERM '" + display + "' is not available through Warden";
            EnqueueLocal(RespWire.Error(message));
        }

        private void AuditDenial(OperationScope scope, byte[] name, string reason)
        {
            RequestContext context = CheckContext(name);
            context.RequestType = scope.RequestType;
            context.Authorization.ResourceType = scope.ResourceType;
            context.Authorization.OperationType = scope.OperationType;
            context.Authorization.ResourceId = _Target?.ResourceId;
            context.Authorization.Result = AuthorizationResultEnum.DeniedImplicit;
            AuditService? audit = _Owner.Audit;
            if (audit != null) audit.PostDenial(context, reason, 403);
        }

        private void DenyLocal(OperationScope scope, byte[] name, string reason, string? message)
        {
            if (IsThrottled() && _Owner.Audit!.Throttled(CheckContext(name), scope.RequestType) != null)
            {
                _Throttled = true;
                Denied(scope, name);
                return;
            }

            AuditDenial(scope, name, reason);
            _Denied = true;
            if (_InMulti) _MultiDirty = true;
            WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Denied);
            EnqueueLocal(message == null ? _NoContainer : RespWire.Error(message));
        }

        private RequestContext NewContext(string method)
        {
            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.Resp;
            context.Method = method;
            context.RawUrl = "/resp";
            context.CorrelationId = _ConnectionTag;
            context.SourceIp = _ClientAddress;
            return context;
        }

        private RequestContext CheckContext(byte[] name)
        {
            RequestContext? current = _Context;
            RequestContext context = NewContext(RespAscii.Display(name));
            if (current != null)
            {
                context.TenantId = current.TenantId;
                context.Authentication = current.Authentication;
                context.SourceIp = current.SourceIp;
            }

            return context;
        }

        #endregion

        #region Containers

        private async ValueTask<bool> SelectIndexAsync(List<byte[]> args, CancellationToken token)
        {
            if (args.Count != 2)
            {
                EnqueueLocal(WrongArity("select"));
                return true;
            }

            long index;
            if (!RespAscii.TryParseInt64(args[1], out index))
            {
                EnqueueLocal(RespWire.Error("ERR value is not an integer or out of range"));
                return true;
            }

            if (index < 0 || index >= _Owner.Options.DatabasesPerTenant)
            {
                EnqueueLocal(RespWire.Error("ERR DB index is out of range"));
                return true;
            }

            OperationScope scope = OperationScopeMap.RespServerCommands["select"];
            RespContainerTarget? target = await ResolveAsync((int)index, null, token).ConfigureAwait(false);
            if (target == null)
            {
                DenyLocal(scope, args[0], "database not available", "NOPERM this principal cannot use database " + index);
                return true;
            }

            if (!await AuthorizeAsync(scope, target.ResourceId, args[0], false, token).ConfigureAwait(false))
            {
                Denied(scope, args[0]);
                return true;
            }

            return await SelectTargetAsync(target, (int)index, token).ConfigureAwait(false);
        }

        private async ValueTask<bool> SelectNameAsync(List<byte[]> args, CancellationToken token)
        {
            if (args.Count != 2)
            {
                EnqueueLocal(WrongArity("pepperx.select"));
                return true;
            }

            OperationScope scope = OperationScopeMap.RespServerCommands["pepperx.select"];
            RespContainerTarget? target = await ResolveAsync(-1, RespAscii.Text(args[1]), token).ConfigureAwait(false);
            if (target == null)
            {
                DenyLocal(scope, args[0], "container not available", "NOPERM this principal cannot use that container");
                return true;
            }

            if (!await AuthorizeAsync(scope, target.ResourceId, args[0], false, token).ConfigureAwait(false))
            {
                Denied(scope, args[0]);
                return true;
            }

            return await SelectTargetAsync(target, -1, token).ConfigureAwait(false);
        }

        private async Task<RespContainerTarget?> ResolveAsync(int index, string? name, CancellationToken token)
        {
            RequestContext? context = _Context;
            if (context == null || context.TenantId == null) return null;
            try
            {
                if (name != null) return await _Owner.Resolver.ResolveNameAsync(context, name, token).ConfigureAwait(false);
                return await _Owner.Resolver.ResolveIndexAsync(context, index, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " container resolution failed: " + e.Message);
                return null;
            }
        }

        private void SetTarget(RespContainerTarget? target, int index)
        {
            _Target = target;
            _SelectedIndex = index;
            _Permits.Clear();
        }

        private async ValueTask<bool> SelectTargetAsync(RespContainerTarget target, int index, CancellationToken token)
        {
            WriteSelect(target.BackendName);
            string answer = await StateAsync(RespReplyActionEnum.State, 1, 0, token).ConfigureAwait(false);

            // SELECT and PEPPERX.SELECT end a snapshot session on the node.
            _SnapshotTarget = null;
            _Permits.Clear();
            if (IsError(answer)) return true;
            if (answer != _Accepted) return Doubt("PEPPERX.SELECT", answer);
            SetTarget(target, index);
            return true;
        }

        private async ValueTask<bool> SelectSnapshotAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            // PEPPERX.SNAPSHOT.SELECT <container> <snapshot> | NONE (archive/SNAPSHOTS_AND_CLONES_PLAN.md S6, SN13).
            OperationScope scope = OperationScopeMap.RespServerCommands["pepperx.snapshot.select"];
            RespContainerTarget? target = null;
            if (args.Count == 3)
            {
                RequestContext? context = _Context;
                try
                {
                    if (context != null && context.TenantId != null) target = await _Owner.Resolver.FindSnapshotContainerAsync(context, RespAscii.Text(args[1]), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    _Owner.Logging?.Warn(_Header + _ConnectionTag + " snapshot container resolution failed: " + e.Message);
                }

                if (target == null)
                {
                    DenyLocal(scope, args[0], "container not available", "NOPERM this principal cannot use that container");
                    return true;
                }

                if (!await AuthorizeAsync(scope, target.ResourceId, args[0], false, token).ConfigureAwait(false))
                {
                    Denied(scope, args[0]);
                    return true;
                }

                _BackendOut.Append("*3\r\n$23\r\nPEPPERX.SNAPSHOT.SELECT\r\n"u8);
                _BackendOut.AppendBulk(target.BackendName);
                _BackendOut.AppendBulk(args[2]);
            }
            else if (args.Count == 2)
            {
                // NONE (or a syntax error the node answers) names no container.
                _BackendOut.Append(raw.Span);
            }
            else
            {
                EnqueueLocal(WrongArity("pepperx.snapshot.select"));
                return true;
            }

            string answer = await StateAsync(RespReplyActionEnum.StateQuiet, 1, 0, token).ConfigureAwait(false);
            if (IsError(answer))
            {
                // The node's message may name the backend container: the client sees its own name.
                string text = answer.Substring(1);
                if (target != null) text = HideBackend(text, target);
                EnqueueLocal(RespWire.Error(text));
                return true;
            }

            if (answer != _Accepted) return Doubt("PEPPERX.SNAPSHOT.SELECT", answer);
            _SnapshotTarget = target;
            _Permits.Clear();
            EnqueueLocal(_Ok);
            return true;
        }

        private static string HideBackend(string text, RespContainerTarget target)
        {
            // The answer Warden sees is cut at a length, which may cut a backend name too: the sentence holding it goes.
            text = text.Replace(target.BackendName, target.FrontendName, StringComparison.Ordinal);
            string name = target.BackendName;
            for (int length = name.Length - 1; length >= 3; length--)
            {
                if (!text.EndsWith(name.Substring(0, length), StringComparison.Ordinal)) continue;
                int sentence = text.LastIndexOf(". ", text.Length - length, StringComparison.Ordinal);
                return sentence > 0 ? text.Substring(0, sentence + 1) : text.Substring(0, text.Length - length).TrimEnd();
            }

            return text;
        }

        private void WriteSelect(string backendName)
        {
            _BackendOut.Append("*2\r\n$14\r\nPEPPERX.SELECT\r\n"u8);
            _BackendOut.AppendBulk(backendName);
        }

        #endregion

        #region Transactions

        // Warden's view runs ahead of the node only by well-formed MULTI, EXEC and DISCARD commands, each with a single
        // outcome that Warden accepts, and none of them changes the container. Until the node has answered them all, only
        // commands that GoesAhead names are forwarded: their authorization depends on the container alone, so it holds
        // whatever the answer is. Everything else, a refusal included, first waits in SettleAsync. The node loop compares
        // each answer before it reaches the client. One that does not fit closes the connection, with every reply behind it.
        private bool GoesAhead(List<byte[]> args)
        {
            byte[] name = args[0];
            if (RespAscii.Is(name, "multi")) return args.Count == 1 && !_InMulti;
            if (RespAscii.Is(name, "exec") || RespAscii.Is(name, "discard")) return EndsAsExpected(args);

            // COPY and MOVE may name another database. Scripts are not mapped here.
            if (RespAscii.Is(name, "copy") || RespAscii.Is(name, "move")) return false;
            OperationScope scope = RespCommandClassifier.Classify(args);
            return scope.IsMapped && scope.ResourceParameter != null && (scope.ResourceType == ResourceTypeEnum.Object || scope.ResourceType == ResourceTypeEnum.SearchIndex);
        }

        private bool EndsAsExpected(List<byte[]> args)
        {
            return args.Count == 1 && _InMulti && !_MultiDirty && _QueuedScripts.Count == 0;
        }

        private void GoAhead(ReadOnlyMemory<byte> raw, RespReplyActionEnum action, bool inMulti)
        {
            lock (_Lock)
            {
                _Replies.Enqueue(new RespPendingReply { Action = action, Remaining = 1 });
                _Unconfirmed++;
                _InMulti = inMulti;
            }

            _MultiDirty = false;
            _QueuedScopes.Clear();
            _BackendOut.Append(raw.Span);
        }

        private async Task SettleAsync(CancellationToken token)
        {
            TaskCompletionSource<string> waiter;
            lock (_Lock)
            {
                if (_Unconfirmed == 0) return;
                waiter = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                _SettledWaiter = waiter;
            }

            await FlushBackendAsync(token).ConfigureAwait(false);
            await AnswerAsync(waiter.Task, token).ConfigureAwait(false);
        }

        private bool Settle(RespReplyActionEnum action, ReadOnlySpan<byte> raw)
        {
            bool fits = action == RespReplyActionEnum.TransactionOk ? raw.SequenceEqual(_Ok) : raw[0] == (byte)'*' || raw[0] == (byte)'_' || raw.StartsWith("-EXECABORT "u8);
            if (!fits)
            {
                _Unfit = true;
                return Doubt(action == RespReplyActionEnum.TransactionOk ? "MULTI or DISCARD" : "EXEC", FirstLine(raw));
            }

            _Out.Append(raw);
            _Unconfirmed--;
            if (_Unconfirmed > 0) return true;
            _SettledWaiter?.TrySetResult(String.Empty);
            _SettledWaiter = null;
            return true;
        }

        private async ValueTask<bool> MultiAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            bool permitted = true;
            if (!_InMulti && args.Count == 1)
            {
                if (_Prefix != null && _Target == null)
                {
                    permitted = false;
                }
                else if (!await AuthorizeAsync(_TransactionScope, _Prefix != null ? _Target?.ResourceId : null, _MultiName, true, token).ConfigureAwait(false))
                {
                    _Denied = true;
                    permitted = false;
                    WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Denied);
                }
            }

            // A RESP2 connection with subscriptions gets an error, and that is an answer to pass on.
            bool subscribed;
            lock (_Lock)
            {
                subscribed = _Subscriptions.Total > 0;
            }

            if (permitted && !subscribed && GoesAhead(args))
            {
                GoAhead(raw, RespReplyActionEnum.TransactionOk, true);
                return true;
            }

            await SettleAsync(token).ConfigureAwait(false);
            string answer = await StateAsync(raw, token).ConfigureAwait(false);
            if (IsError(answer)) return true;
            if (answer != _Accepted || _InMulti || args.Count != 1) return Doubt("MULTI", answer);
            _InMulti = true;
            _MultiDirty = !permitted;
            return true;
        }

        private async ValueTask<bool> DiscardAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            if (EndsAsExpected(args))
            {
                GoAhead(raw, RespReplyActionEnum.TransactionOk, false);
                return true;
            }

            string answer = await StateAsync(raw, token).ConfigureAwait(false);
            if (IsError(answer))
            {
                // A malformed DISCARD leaves the transaction open. A correct one cannot fail inside a transaction.
                return !_InMulti || args.Count != 1 || Doubt("DISCARD", answer);
            }

            if (answer != _Accepted || !_InMulti) return Doubt("DISCARD", answer);
            await EndMultiAsync("in MULTI; discarded", token).ConfigureAwait(false);
            return true;
        }

        private async ValueTask<bool> ExecAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            if (args.Count == 1 && _InMulti && !_MultiDirty && !await ConfirmQueuedCommandsAsync(token).ConfigureAwait(false))
            {
                await SettleAsync(token).ConfigureAwait(false);
                _MultiDirty = true;
            }

            if (EndsAsExpected(args))
            {
                GoAhead(raw, RespReplyActionEnum.TransactionResult, false);
                return true;
            }

            string answer;
            if (!_InMulti)
            {
                answer = await StateAsync(raw, token).ConfigureAwait(false);
                return IsError(answer) || Doubt("EXEC", answer);
            }

            if (args.Count == 1 && !_MultiDirty && _QueuedScripts.Count > 0 && !await ConfirmQueuedScriptsAsync(token).ConfigureAwait(false)) _MultiDirty = true;
            if (_MultiDirty)
            {
                _BackendOut.Append(_DiscardCommand);
                answer = await StateAsync(RespReplyActionEnum.StateQuiet, 1, 0, token).ConfigureAwait(false);
                if (answer != _Accepted) return Doubt("DISCARD", answer);
                await EndMultiAsync("in MULTI; not run, EXEC was refused", token).ConfigureAwait(false);
                EnqueueLocal(_ExecAbort);
                return true;
            }

            if (args.Count == 1)
            {
                // Before the answer, because the client may hang up while the node still runs the transaction.
                if (_DenialsAfterExec != null && _ConfirmedPolicy != null && _ConfirmedPolicy.Refuses) _DenialsDue = _DenialsAfterExec;
                await ForgetQueuedScriptsAsync("in MULTI; the outcome is in the reply to EXEC", token).ConfigureAwait(false);
            }

            answer = await StateAsync(raw, token).ConfigureAwait(false);

            // A list of replies, no list because a watched key changed, or an abort: the transaction is over. After any
            // other answer it may still be open on the node.
            if (!answer.StartsWith('*') && !answer.StartsWith('_') && !answer.StartsWith("-EXECABORT ", StringComparison.Ordinal)) return Doubt("EXEC", answer);
            await EndMultiAsync("in MULTI; not run, EXEC was refused", token).ConfigureAwait(false);
            return true;
        }

        private Task EndMultiAsync(string outcome, CancellationToken token)
        {
            _InMulti = false;
            _MultiDirty = false;
            _QueuedScopes.Clear();
            return ForgetQueuedScriptsAsync(outcome, token);
        }

        // A SELECT of the database that is selected already changes nothing, so it may be queued. StackExchange.Redis sends
        // one after each script of a transaction, because a script may have selected another database.
        private bool KeepsDatabase(List<byte[]> args)
        {
            return args.Count == 2 && RespAscii.Is(args[0], "select") && RespAscii.TryParseInt64(args[1], out long index) && index >= 0 && index == _SelectedIndex;
        }

        private bool RefusedInMulti(List<byte[]> args)
        {
            byte[] name = args[0];
            if (RespAscii.Is(name, "select") || RespAscii.Is(name, "pepperx.select") || RespAscii.Is(name, "auth") || RespAscii.Is(name, "hello") || RespAscii.Is(name, "pubsub")) return true;
            if (SubscribeKind(name) >= 0 || UnsubscribeKind(name) >= 0) return true;
            if (_Prefix != null && !_IsSystemAdmin)
            {
                if (RespAscii.Is(name, "info")) return true;
                if (RespAscii.Is(name, "config") && args.Count >= 2 && RespAscii.Is(args[1], "get")) return true;
                if (RespAscii.Is(name, "client") && args.Count >= 2 && (RespAscii.Is(args[1], "list") || RespAscii.Is(args[1], "info"))) return true;
            }

            return false;
        }

        private static bool HasDatabaseOption(List<byte[]> args)
        {
            for (int i = 3; i < args.Count; i++)
            {
                if (RespAscii.Is(args[i], "db")) return true;
            }

            return false;
        }

        #endregion

        #region Scripts

        private async ValueTask<bool> ScriptAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            ScriptingSettings settings = _Owner.Options.Scripting();
            OperationScope scope = settings.Enabled ? RespCommandClassifier.ClassifyScript(args) : OperationScopeMap.Unmapped;

            // Everything else is denied, except the HELP subcommands.
            if (!scope.IsMapped) return await GenericAsync(args, raw, token).ConfigureAwait(false);

            byte[] name = args[0];
            bool runs = !RespAscii.Is(name, "script") && !RespAscii.Is(name, "function");
            if (runs && !_InMulti) await ScriptRoomAsync(token).ConfigureAwait(false);
            if (runs && _Prefix != null && _Target == null)
            {
                DenyLocal(scope, name, "no container selected", null);
                return true;
            }

            if (!await AuthorizeAsync(scope, null, name, true, token).ConfigureAwait(false))
            {
                Denied(scope, name);
                return true;
            }

            OperationScope container = OperationScopeMap.ScriptContainer;
            if (runs && !await AuthorizeAsync(container, _Prefix != null ? _Target?.ResourceId : null, name, true, token).ConfigureAwait(false))
            {
                Denied(container, name);
                return true;
            }

            RespScriptPolicy? policy = await ConfirmPolicyAsync(settings, token).ConfigureAwait(false);
            if (policy == null)
            {
                DenyLocal(scope, name, _NotConfirmed, "NOPERM scripts are not available: Warden could not give the node this connection's permissions");
                return true;
            }

            if (_InMulti) _QueuedScripts[scope] = name;
            string? description = runs ? null : RespScriptRecord.Describe(args);
            if (description != null)
            {
                RespScriptRecord record = new RespScriptRecord(ScriptContext(scope, name), description, settings.AuditFunctionSource ? RespScriptRecord.SourceOf(args) : null);
                if (_InMulti)
                {
                    _QueuedRecords.Enqueue(record);
                }
                else
                {
                    EnqueueScript(RespReplyActionEnum.ScriptManaged, record);
                    _BackendOut.Append(raw.Span);
                    return true;
                }
            }

            if (runs && !_InMulti)
            {
                lock (_Lock)
                {
                    _Scripts++;
                    _Replies.Enqueue(new RespPendingReply { Action = RespReplyActionEnum.Relay, Remaining = 1, IsScript = true });
                }

                _BackendOut.Append(raw.Span);
            }
            else
            {
                Forward(raw, RespReplyActionEnum.Relay, 1);
            }

            if (runs && _InMulti) _DenialsAfterExec = new RespScriptRecord(ScriptContext(scope, name), null, null);
            else if (runs && policy.Refuses) _DenialsDue = new RespScriptRecord(ScriptContext(scope, name), null, null);

            return true;
        }

        private async Task ScriptRoomAsync(CancellationToken token)
        {
            TaskCompletionSource<string> waiter;
            lock (_Lock)
            {
                if (_Scripts < _MaxScripts) return;
                waiter = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                _ScriptWaiter = waiter;
            }

            await FlushBackendAsync(token).ConfigureAwait(false);
            await AnswerAsync(waiter.Task, token).ConfigureAwait(false);
        }

        private async Task<bool> ConfirmQueuedCommandsAsync(CancellationToken token)
        {
            // They were permitted when they were queued, and the node runs them now. Costs nothing while no rule changed.
            foreach (KeyValuePair<OperationScope, byte[]> entry in _QueuedScopes)
            {
                string? resourceId = _Prefix != null && entry.Key.ResourceParameter != null ? _Target?.ResourceId : null;
                if (await AuthorizeAsync(entry.Key, resourceId, entry.Value, true, token).ConfigureAwait(false)) continue;
                _Denied = true;
                WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Denied);
                return false;
            }

            return true;
        }

        private async Task<bool> ConfirmQueuedScriptsAsync(CancellationToken token)
        {
            // The node applies the rules it has when EXEC arrives, so they must be the ones in force now, not those in force
            // when the script was queued.
            ScriptingSettings settings = _Owner.Options.Scripting();
            foreach (KeyValuePair<OperationScope, byte[]> entry in _QueuedScripts)
            {
                byte[] name = entry.Value;
                bool runs = !RespAscii.Is(name, "script") && !RespAscii.Is(name, "function");
                bool permitted = settings.Enabled
                    && await AuthorizeAsync(entry.Key, null, name, true, token).ConfigureAwait(false)
                    && (!runs || await AuthorizeAsync(OperationScopeMap.ScriptContainer, _Prefix != null ? _Target?.ResourceId : null, name, true, token).ConfigureAwait(false));
                if (permitted) continue;
                _Denied = true;
                WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Denied);
                return false;
            }

            if (await ConfirmPolicyAsync(settings, token).ConfigureAwait(false) != null) return true;
            foreach (KeyValuePair<OperationScope, byte[]> entry in _QueuedScripts) AuditDenial(entry.Key, entry.Value, _NotConfirmed);
            _Denied = true;
            WardenTelemetry.RecordRequest(ProtocolEnum.Resp, RequestOutcomeEnum.Denied);
            return false;
        }

        private async Task<RespScriptPolicy?> ConfirmPolicyAsync(ScriptingSettings settings, CancellationToken token)
        {
            RequestContext? context = _Context;
            if (context == null || _Origin == null) return null;
            RespScriptPolicy policy;
            try
            {
                policy = await _Owner.ScriptPolicies.GetAsync(context, _Target, settings, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " script permissions could not be built: " + e.GetType().Name + ": " + e.Message);
                return null;
            }

            RespScriptPolicy? confirmed = _ConfirmedPolicy;
            if (ReferenceEquals(confirmed, policy)) return policy;
            if (confirmed != null && String.Equals(confirmed.Json, policy.Json, StringComparison.Ordinal))
            {
                _ConfirmedPolicy = policy;
                return policy;
            }

            // Until the node answers, it may have the old rules or none, so nothing else may be forwarded.
            // A new context also drops the refusals the node has not reported yet, so ask for them first.
            _ConfirmedPolicy = null;
            AppendDenials();
            TaskCompletionSource<bool> waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_Lock)
            {
                _ContextWaiter = waiter;
                _Replies.Enqueue(new RespPendingReply { Action = RespReplyActionEnum.ScriptContext, Remaining = 1 });
            }

            _BackendOut.Append("*2\r\n$21\r\nPEPPERX.SCRIPTCONTEXT\r\n"u8);
            _BackendOut.AppendBulk(policy.Json);
            await FlushBackendAsync(token).ConfigureAwait(false);
            if (!await waiter.Task.WaitAsync(token).ConfigureAwait(false)) return null;
            _ConfirmedPolicy = policy;
            return policy;
        }

        private RequestContext ScriptContext(OperationScope scope, byte[] name)
        {
            RequestContext context = CheckContext(name);
            context.RequestType = scope.RequestType;
            context.Authorization.ResourceType = scope.ResourceType;
            context.Authorization.OperationType = scope.OperationType;
            return context;
        }

        private void EnqueueScript(RespReplyActionEnum action, RespScriptRecord record)
        {
            lock (_Lock)
            {
                if (action == RespReplyActionEnum.ScriptDenials) _DenialsOutstanding++;
                _Replies.Enqueue(new RespPendingReply { Action = action, Remaining = 1, Record = record });
            }
        }

        private void AppendDenials()
        {
            // One question after the scripts of a batch covers them all. The node answers it at once inside MULTI.
            RespScriptRecord? record = _DenialsDue;
            if (record == null || _Origin == null) return;
            _DenialsDue = null;
            EnqueueScript(RespReplyActionEnum.ScriptDenials, record);
            _BackendOut.Append("*1\r\n$21\r\nPEPPERX.SCRIPTDENIALS\r\n"u8);
        }

        private async Task ForgetQueuedScriptsAsync(string outcome, CancellationToken token)
        {
            _DenialsAfterExec = null;
            _QueuedScripts.Clear();
            while (_QueuedRecords.Count > 0)
            {
                // Each with its own record, however many there are.
                RespScriptRecord record = _QueuedRecords.Dequeue();
                ScriptAudit.Managed(_Owner.Audit, record.Context, record.Description + " (" + outcome + ")", null, record.Source);
                await WaitForAuditAsync(record.Context, token).ConfigureAwait(false);
            }
        }

        private ValueTask WaitForAuditAsync(RequestContext? context, CancellationToken token)
        {
            return _Owner.Audit == null || context == null ? ValueTask.CompletedTask : _Owner.Audit.WaitAsync(context, token);
        }

        private async Task CollectLastDenialsAsync()
        {
            // A client must not be able to keep a refused command out of the audit by hanging up.
            RespScriptRecord? last = _DenialsDue;
            try
            {
                using (CancellationTokenSource limit = new CancellationTokenSource(_DenialsWaitMs))
                {
                    bool open = _Origin != null && _Closing != null && !_Closing.IsCancellationRequested;
                    if (open && last != null)
                    {
                        AppendDenials();
                        await FlushBackendAsync(limit.Token).ConfigureAwait(false);
                        last = null;
                    }

                    TaskCompletionSource? waiter = null;
                    lock (_Lock)
                    {
                        if (open && _DenialsOutstanding > 0)
                        {
                            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            _DenialsWaiter = waiter;
                        }
                    }

                    if (waiter != null) await waiter.Task.WaitAsync(limit.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Out of time, or the node is gone: recorded below.
            }

            List<RespScriptRecord> missed = new List<RespScriptRecord>();
            if (last != null) missed.Add(last);
            lock (_Lock)
            {
                _DenialsWaiter = null;
                if (_DenialsOutstanding > 0)
                {
                    foreach (RespScriptRecord record in _Replies.Records(RespReplyActionEnum.ScriptDenials)) missed.Add(record);
                    _DenialsOutstanding = 0;
                }
            }

            foreach (RespScriptRecord record in missed) ScriptAudit.Unknown(_Owner.Audit, record.Context, ScriptAudit.ConnectionEnded);
        }

        private void ReadDenials(CommandReply reply, RespScriptRecord? record)
        {
            _DenialsOutstanding--;
            if (_DenialsOutstanding == 0)
            {
                _DenialsWaiter?.TrySetResult();
                _DenialsWaiter = null;
            }

            if (record == null) return;
            if (reply.IsError || reply.Items == null)
            {
                string answer = reply.Bytes == null ? reply.Kind.ToString() : RespAscii.Text(reply.Bytes).Replace('\0', ' ');
                ScriptAudit.Unknown(_Owner.Audit, record.Context, "the node did not report which commands it refused inside scripts: " + answer);
                return;
            }

            foreach (CommandReply item in reply.Items)
            {
                if (item.Items == null || item.Items.Count < 3 || item.Items[0].Bytes == null) continue;
                string script = item.Items[1].Bytes == null ? "unknown" : RespAscii.Printable(item.Items[1].Bytes!, 64);
                ScriptAudit.Refused(_Owner.Audit, record.Context, RespAscii.Display(item.Items[0].Bytes!), script, item.Items[2].Integer);
            }
        }

        #endregion

        #region Pub-Sub

        private static int SubscribeKind(byte[] name)
        {
            if (RespAscii.Is(name, "subscribe")) return _Channels;
            if (RespAscii.Is(name, "psubscribe")) return _Patterns;
            if (RespAscii.Is(name, "ssubscribe")) return _Shards;
            return -1;
        }

        private static int UnsubscribeKind(byte[] name)
        {
            if (RespAscii.Is(name, "unsubscribe")) return _Channels;
            if (RespAscii.Is(name, "punsubscribe")) return _Patterns;
            if (RespAscii.Is(name, "sunsubscribe")) return _Shards;
            return -1;
        }

        private async ValueTask<bool> SubscribeAsync(int kind, List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            if (args.Count < 2) return await GenericAsync(args, raw, token).ConfigureAwait(false);
            OperationScope scope = RespCommandClassifier.Classify(args);
            RespChannelPrefix? prefix = _Prefix;
            if (prefix != null)
            {
                for (int i = 1; i < args.Count; i++)
                {
                    if (RespChannelPrefix.IsKeyspace(args[i]))
                    {
                        DenyLocal(scope, args[0], "keyspace notifications", "NOPERM keyspace notifications are not available through Warden");
                        return true;
                    }
                }
            }

            if (!await AuthorizeAsync(scope, null, args[0], true, token).ConfigureAwait(false))
            {
                Denied(scope, args[0]);
                return true;
            }

            WriteChannels(kind, args, raw);
            return await ConfirmAsync(kind, true, args, token).ConfigureAwait(false);
        }

        private async ValueTask<bool> UnsubscribeAsync(int kind, List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            WriteChannels(kind, args, raw);
            return await ConfirmAsync(kind, false, args, token).ConfigureAwait(false);
        }

        private void WriteChannels(int kind, List<byte[]> args, ReadOnlyMemory<byte> raw)
        {
            // The node does not answer the question on a connection that is subscribed.
            AppendDenials();
            RespChannelPrefix? prefix = _Prefix;
            if (prefix == null || args.Count == 1)
            {
                _BackendOut.Append(raw.Span);
                return;
            }

            byte[] namePrefix = kind == _Patterns ? prefix.Pattern : prefix.Channel;
            _BackendOut.AppendHeader((byte)'*', args.Count);
            _BackendOut.AppendBulk(args[0]);
            for (int i = 1; i < args.Count; i++) _BackendOut.AppendBulk(namePrefix, args[i]);
        }

        private async ValueTask<bool> ConfirmAsync(int kind, bool subscribe, List<byte[]> args, CancellationToken token)
        {
            int expected;
            lock (_Lock)
            {
                expected = _Subscriptions.Expect(kind, subscribe, args.GetRange(1, args.Count - 1));
            }

            // The node loop follows each confirmation and ends the connection at the first one that does not fit.
            await StateAsync(RespReplyActionEnum.PubSubConfirm, expected, 0, token).ConfigureAwait(false);
            return true;
        }

        private async ValueTask<bool> PublishAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            RespChannelPrefix? prefix = _Prefix;
            if (args.Count != 3 || prefix == null) return await GenericAsync(args, raw, token).ConfigureAwait(false);
            OperationScope scope = RespCommandClassifier.Classify(args);
            if (!await AuthorizeAsync(scope, null, args[0], true, token).ConfigureAwait(false))
            {
                Denied(scope, args[0]);
                return true;
            }

            if (_InMulti) _QueuedScopes[scope] = args[0];
            Enqueue(RespReplyActionEnum.Relay, 1, 0);
            _BackendOut.Append("*3\r\n"u8);
            _BackendOut.AppendBulk(args[0]);
            _BackendOut.AppendBulk(prefix.Channel, args[1]);
            _BackendOut.AppendBulk(args[2]);
            return true;
        }

        private async ValueTask<bool> PubSubAsync(List<byte[]> args, ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            RespChannelPrefix? prefix = _Prefix;
            if (args.Count < 2 || prefix == null) return await GenericAsync(args, raw, token).ConfigureAwait(false);
            byte[] sub = args[1];
            bool channels = RespAscii.Is(sub, "channels") || RespAscii.Is(sub, "shardchannels");
            bool numsub = RespAscii.Is(sub, "numsub") || RespAscii.Is(sub, "shardnumsub");
            OperationScope scope = RespCommandClassifier.Classify(args);
            if (RespAscii.Is(sub, "numpat") && !_IsSystemAdmin)
            {
                DenyLocal(scope, args[0], "PUBSUB NUMPAT is node-wide", "NOPERM PUBSUB NUMPAT counts every tenant's patterns and is not available to tenants");
                return true;
            }

            if ((!channels && !numsub) || (channels && args.Count > 3)) return await GenericAsync(args, raw, token).ConfigureAwait(false);
            if (!await AuthorizeAsync(scope, null, args[0], true, token).ConfigureAwait(false))
            {
                Denied(scope, args[0]);
                return true;
            }

            if (channels)
            {
                Enqueue(RespReplyActionEnum.PubSubChannels, 1, 0);
                _BackendOut.Append("*3\r\n"u8);
                _BackendOut.AppendBulk(_PubSubCommand);
                _BackendOut.AppendBulk(sub);
                _BackendOut.AppendBulk(prefix.Pattern, args.Count == 3 ? args[2] : _Star);
                return true;
            }

            Enqueue(RespReplyActionEnum.PubSubNumSub, 1, 0);
            _BackendOut.AppendHeader((byte)'*', args.Count);
            _BackendOut.AppendBulk(_PubSubCommand);
            _BackendOut.AppendBulk(sub);
            for (int i = 2; i < args.Count; i++) _BackendOut.AppendBulk(prefix.Channel, args[i]);
            return true;
        }

        #endregion

        #region Tenant-Replies

        private void TenantInfo(List<byte[]> args)
        {
            List<string> sections = new List<string>();
            for (int i = 1; i < args.Count; i++) sections.Add(RespAscii.Text(args[i]));
            string text = RespTenantReplies.Info(sections, Facts(), _Owner.Options.ListenerPort);
            EnqueueLocal(Verbatim(text));
        }

        private void TenantConfigGet(List<byte[]> args)
        {
            if (args.Count < 3)
            {
                EnqueueLocal(RespWire.Error("ERR wrong number of arguments for 'config|get' command"));
                return;
            }

            List<string> patterns = new List<string>();
            for (int i = 2; i < args.Count; i++) patterns.Add(RespAscii.Text(args[i]));
            List<KeyValuePair<string, string>> pairs = RespTenantReplies.ConfigGet(patterns, _Owner.Options.DatabasesPerTenant);
            RespOutputBuffer buffer = new RespOutputBuffer();
            if (_ClientResp3) buffer.AppendHeader((byte)'%', pairs.Count);
            else buffer.AppendHeader((byte)'*', pairs.Count * 2L);
            foreach (KeyValuePair<string, string> pair in pairs)
            {
                buffer.AppendBulk(pair.Key);
                buffer.AppendBulk(pair.Value);
            }

            EnqueueLocal(buffer.Memory.ToArray());
        }

        private void TenantClient(List<byte[]> args)
        {
            RespConnectionFacts facts = Facts();
            bool list = RespAscii.Is(args[1], "list");
            if (list)
            {
                for (int i = 2; i < args.Count; i++)
                {
                    if (RespAscii.Is(args[i], "id"))
                    {
                        bool mine = false;
                        for (int j = i + 1; j < args.Count; j++)
                        {
                            long id;
                            if (RespAscii.TryParseInt64(args[j], out id) && id == facts.Id) mine = true;
                        }

                        if (!mine)
                        {
                            EnqueueLocal(Verbatim(String.Empty));
                            return;
                        }

                        break;
                    }
                }
            }

            EnqueueLocal(Verbatim(RespTenantReplies.ClientLine(facts)));
        }

        private RespConnectionFacts Facts()
        {
            RespConnectionFacts facts = new RespConnectionFacts();
            facts.Id = Interlocked.Read(ref _BackendClientId);
            facts.Address = _Session.ClientEndPoint?.ToString() ?? String.Empty;
            facts.LocalAddress = _Session.LocalEndPoint?.ToString() ?? String.Empty;
            facts.Name = _ClientName;
            facts.ConnectedUtc = _ConnectedUtc;
            facts.LastCommandUtc = _LastCommandUtc;
            facts.Database = _SelectedIndex;
            facts.Container = _SelectedIndex < 0 ? _Target?.FrontendName : null;
            facts.Subscriptions = _Subscriptions.CountOf(_Channels);
            facts.PatternSubscriptions = _Subscriptions.CountOf(_Patterns);
            facts.ShardSubscriptions = _Subscriptions.CountOf(_Shards);
            facts.InMulti = _InMulti;
            facts.Protocol = _ClientResp3 ? 3 : 2;
            facts.LibraryName = _LibraryName;
            facts.LibraryVersion = _LibraryVersion;
            facts.User = RequestHistoryState.PrincipalNameOf(_Context) ?? "default";
            facts.LastCommand = Encoding.ASCII.GetString(_LastCommand).ToLowerInvariant();
            facts.Commands = _CommandCount;
            return facts;
        }

        #endregion

        #region Node-Loop

        private async Task BackendLoopAsync(TcpOriginConnection origin, TaskCompletionSource answered, CancellationToken token)
        {
            byte[] buffer = new byte[16384];
            int filled = 0;
            long needed = 0;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (filled == buffer.Length || needed > buffer.Length)
                    {
                        long size = Math.Min(Array.MaxLength, Math.Max(needed, (long)buffer.Length * 2));
                        byte[] grown = new byte[size];
                        Buffer.BlockCopy(buffer, 0, grown, 0, filled);
                        buffer = grown;
                    }

                    int read = await origin.Stream.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), token).ConfigureAwait(false);
                    if (read == 0) break;
                    answered.TrySetResult();
                    filled += read;
                    int offset;
                    bool ok;
                    lock (_Lock)
                    {
                        ok = ProcessReplies(buffer, filled, out offset, out needed);
                    }

                    if (offset > 0)
                    {
                        Buffer.BlockCopy(buffer, offset, buffer, 0, filled - offset);
                        filled -= offset;
                    }

                    await FlushRepliesAsync(token).ConfigureAwait(false);
                    if (!ok) break;
                    CheckDrain();
                    await WaitForAuditAsync(_Context, token).ConfigureAwait(false);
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
                    WardenTelemetry.RecordBackendCall("resp", "closed");
                    Cancel();
                }
            }
        }

        private bool ProcessReplies(byte[] buffer, int filled, out int offset, out long needed)
        {
            offset = 0;
            needed = 0;
            while (offset < filled)
            {
                ReadOnlySpan<byte> span = new ReadOnlySpan<byte>(buffer, offset, filled - offset);
                bool hasHead = _Replies.Count > 0;
                RespReplyActionEnum action = hasHead ? _Replies.Head().Action : RespReplyActionEnum.Relay;
                bool subscribed = _Subscriptions.Total > 0;
                bool parse = span[0] == (byte)'>' || (span[0] == (byte)'*' && subscribed && !_Resp3) || (hasHead && action != RespReplyActionEnum.Relay);
                if (parse)
                {
                    CommandReply? reply;
                    int consumed;
                    long need;
                    string? error;
                    RespParseStatusEnum status = RespReplyReader.TryRead(span, out reply, out consumed, out need, out error);
                    if (status == RespParseStatusEnum.Incomplete)
                    {
                        needed = need;
                        return true;
                    }

                    if (status == RespParseStatusEnum.Error || reply == null)
                    {
                        _Owner.Logging?.Warn(_Header + _ConnectionTag + " unreadable node reply: " + error);
                        return false;
                    }

                    ReadOnlySpan<byte> raw = span.Slice(0, consumed);
                    offset += consumed;
                    if (IsMessage(reply, subscribed))
                    {
                        WriteMessage(reply, raw);
                        continue;
                    }

                    if (reply.Kind == CommandReplyKindEnum.Push && action != RespReplyActionEnum.PubSubConfirm)
                    {
                        if (_Prefix == null) _Out.Append(raw);
                        continue;
                    }

                    if (!hasHead)
                    {
                        _Owner.Logging?.Warn(_Header + _ConnectionTag + " node reply with no command waiting");
                        return false;
                    }

                    if (!Complete(reply, raw)) return false;
                }
                else
                {
                    int length;
                    long need;
                    string? error;
                    RespParseStatusEnum status = RespReplyReader.TryMeasure(span, out length, out need, out error);
                    if (status == RespParseStatusEnum.Incomplete)
                    {
                        needed = need;
                        return true;
                    }

                    if (status == RespParseStatusEnum.Error)
                    {
                        _Owner.Logging?.Warn(_Header + _ConnectionTag + " unreadable node reply: " + error);
                        return false;
                    }

                    offset += length;
                    if (!hasHead)
                    {
                        _Owner.Logging?.Warn(_Header + _ConnectionTag + " node reply with no command waiting");
                        return false;
                    }

                    _Out.Append(span.Slice(0, length));
                    Advance();
                }
            }

            return true;
        }

        private bool Complete(CommandReply reply, ReadOnlySpan<byte> raw)
        {
            ref RespPendingReply head = ref _Replies.Head();
            switch (head.Action)
            {
                case RespReplyActionEnum.ClientId:
                    if (reply.Kind == CommandReplyKindEnum.Integer) Interlocked.Exchange(ref _BackendClientId, reply.Integer);
                    break;
                case RespReplyActionEnum.Hello:
                    if (!reply.IsError && head.Protocol != 0) _Resp3 = head.Protocol == 3;
                    _Out.Append(raw);
                    Answered(raw);
                    break;
                case RespReplyActionEnum.State:
                    _Out.Append(raw);
                    Answered(raw);
                    break;
                case RespReplyActionEnum.StateQuiet:
                    Answered(raw);
                    break;
                case RespReplyActionEnum.TransactionOk:
                case RespReplyActionEnum.TransactionResult:
                    if (!Settle(head.Action, raw)) return false;
                    break;
                case RespReplyActionEnum.PubSubConfirm:
                    if (!Confirmation(reply, raw)) return false;

                    // One error answers the whole command, unless it refused one name of several.
                    if (head.Remaining == 1) Answered(raw);
                    break;
                case RespReplyActionEnum.PubSubChannels:
                    Channels(reply, raw);
                    break;
                case RespReplyActionEnum.PubSubNumSub:
                    NumSub(reply, raw);
                    break;
                case RespReplyActionEnum.ScriptContext:
                    bool taken = reply.Kind == CommandReplyKindEnum.SimpleString && reply.Bytes != null && RespAscii.Is(reply.Bytes, "ok");
                    if (!taken) _Owner.Logging?.Warn(_Header + _ConnectionTag + " the node refused the script context: " + (reply.Bytes == null ? reply.Kind.ToString() : RespAscii.Text(reply.Bytes)));
                    _ContextWaiter?.TrySetResult(taken);
                    _ContextWaiter = null;
                    break;
                case RespReplyActionEnum.ScriptDenials:
                    ReadDenials(reply, head.Record);
                    break;
                case RespReplyActionEnum.ScriptManaged:
                    if (head.Record != null) ScriptAudit.Managed(_Owner.Audit, head.Record.Context, reply.IsError ? "refused by the node: " + head.Record.Description : head.Record.Description ?? String.Empty, reply.IsError ? 400 : 200, head.Record.Source);
                    _Out.Append(raw);
                    break;
                default:
                    _Out.Append(raw);
                    break;
            }

            Advance();
            return true;
        }

        private void Answered(ReadOnlySpan<byte> raw)
        {
            _StateWaiter?.TrySetResult(FirstLine(raw));
            _StateWaiter = null;
        }

        private static string FirstLine(ReadOnlySpan<byte> raw)
        {
            int end = raw.IndexOf((byte)'\r');
            return Encoding.Latin1.GetString(raw.Slice(0, Math.Min(end < 0 ? raw.Length : end, _MaxAnswerLength)));
        }

        private void Advance()
        {
            ref RespPendingReply head = ref _Replies.Head();
            head.Remaining--;
            if (head.Remaining > 0) return;
            if (head.IsScript)
            {
                _Scripts--;
                _ScriptWaiter?.TrySetResult(String.Empty);
                _ScriptWaiter = null;
            }

            _Replies.Dequeue();
            DrainLocals();
        }

        private void DrainLocals()
        {
            while (_Replies.Count > 0)
            {
                ref RespPendingReply head = ref _Replies.Head();
                if (head.Action != RespReplyActionEnum.Local) break;
                _Out.Append(head.Local ?? Array.Empty<byte>());
                _Replies.Dequeue();
            }

            if (_Replies.Count == 0 && _IdleWaiter != null)
            {
                _IdleWaiter.TrySetResult();
                _IdleWaiter = null;
            }
        }

        private bool IsMessage(CommandReply reply, bool subscribed)
        {
            bool shape = reply.Kind == CommandReplyKindEnum.Push || (reply.Kind == CommandReplyKindEnum.Array && subscribed && !_Resp3);
            if (!shape || reply.Items == null || reply.Items.Count < 3) return false;
            byte[]? kind = reply.Items[0].Bytes;
            if (kind == null) return false;
            return RespAscii.Is(kind, "message") || RespAscii.Is(kind, "pmessage") || RespAscii.Is(kind, "smessage");
        }

        private void WriteMessage(CommandReply reply, ReadOnlySpan<byte> raw)
        {
            RespChannelPrefix? prefix = _Prefix;
            if (prefix == null)
            {
                _Out.Append(raw);
                return;
            }

            IReadOnlyList<CommandReply> items = reply.Items!;
            List<CommandReply> rebuilt = new List<CommandReply>(items.Count);
            rebuilt.Add(items[0]);
            int next = 1;
            if (RespAscii.Is(items[0].Bytes!, "pmessage"))
            {
                byte[] pattern;
                if (items.Count < 4 || !prefix.TryStripPattern(items[1].Bytes, out pattern))
                {
                    WardenTelemetry.RecordRewriteError(ProtocolEnum.Resp);
                    return;
                }

                rebuilt.Add(CommandReply.Bulk(pattern));
                next = 2;
            }

            byte[] channel;
            if (!prefix.TryStripChannel(items[next].Bytes, out channel))
            {
                WardenTelemetry.RecordRewriteError(ProtocolEnum.Resp);
                return;
            }

            rebuilt.Add(CommandReply.Bulk(channel));
            for (int i = next + 1; i < items.Count; i++) rebuilt.Add(items[i]);
            RespWire.Write(_Out, reply.Kind == CommandReplyKindEnum.Push ? CommandReply.PushOf(rebuilt) : CommandReply.Arr(rebuilt), _Resp3);
        }

        private bool Confirmation(CommandReply reply, ReadOnlySpan<byte> raw)
        {
            RespChannelPrefix? prefix = _Prefix;
            byte[]? named = reply.Items != null && reply.Items.Count == 3 ? reply.Items[1].Bytes : null;
            byte[]? name = named;
            if (named != null && prefix != null)
            {
                byte[] stripped;
                bool own = _Subscriptions.Kind == _Patterns ? prefix.TryStripPattern(named, out stripped) : prefix.TryStripChannel(named, out stripped);
                name = own ? stripped : null;
            }

            if (!_Subscriptions.Confirm(reply, name) || (named != null && name == null))
            {
                WardenTelemetry.RecordRewriteError(ProtocolEnum.Resp);
                _Owner.Logging?.Warn(_Header + _ConnectionTag + " closing: the node did not confirm a subscription as expected");
                return false;
            }

            if (prefix == null || reply.IsError || name == null)
            {
                _Out.Append(raw);
                return true;
            }

            List<CommandReply> rebuilt = new List<CommandReply> { reply.Items![0], CommandReply.Bulk(name), reply.Items[2] };
            RespWire.Write(_Out, reply.Kind == CommandReplyKindEnum.Push ? CommandReply.PushOf(rebuilt) : CommandReply.Arr(rebuilt), _Resp3);
            return true;
        }

        private void Channels(CommandReply reply, ReadOnlySpan<byte> raw)
        {
            RespChannelPrefix? prefix = _Prefix;
            if (prefix == null || reply.IsError || reply.Items == null)
            {
                _Out.Append(raw);
                return;
            }

            List<CommandReply> kept = new List<CommandReply>(reply.Items.Count);
            foreach (CommandReply item in reply.Items)
            {
                byte[] name;
                if (prefix.TryStripChannel(item.Bytes, out name)) kept.Add(CommandReply.Bulk(name));
            }

            RespWire.Write(_Out, reply.Kind == CommandReplyKindEnum.Set ? CommandReply.SetOf(kept) : CommandReply.Arr(kept), _Resp3);
        }

        private void NumSub(CommandReply reply, ReadOnlySpan<byte> raw)
        {
            RespChannelPrefix? prefix = _Prefix;
            if (prefix == null || reply.IsError)
            {
                _Out.Append(raw);
                return;
            }

            if (reply.Kind == CommandReplyKindEnum.Map && reply.Entries != null)
            {
                List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>(reply.Entries.Count);
                foreach (KeyValuePair<CommandReply, CommandReply> entry in reply.Entries)
                {
                    byte[] name;
                    if (prefix.TryStripChannel(entry.Key.Bytes, out name)) entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(name), entry.Value));
                }

                RespWire.Write(_Out, CommandReply.MapOf(entries), _Resp3);
                return;
            }

            if (reply.Items == null)
            {
                _Out.Append(raw);
                return;
            }

            List<CommandReply> items = new List<CommandReply>(reply.Items.Count);
            for (int i = 0; i + 1 < reply.Items.Count; i += 2)
            {
                byte[] name;
                if (!prefix.TryStripChannel(reply.Items[i].Bytes, out name)) continue;
                items.Add(CommandReply.Bulk(name));
                items.Add(reply.Items[i + 1]);
            }

            RespWire.Write(_Out, CommandReply.Arr(items), _Resp3);
        }

        #endregion

        #region Output

        private void EnqueueLocal(byte[] bytes)
        {
            lock (_Lock)
            {
                if (_Replies.Count == 0) _Out.Append(bytes);
                else _Replies.Enqueue(new RespPendingReply { Action = RespReplyActionEnum.Local, Local = bytes });
            }
        }

        private void Enqueue(RespReplyActionEnum action, int remaining, int protocol)
        {
            lock (_Lock)
            {
                _Replies.Enqueue(new RespPendingReply { Action = action, Remaining = remaining, Protocol = protocol });
            }
        }

        private void Forward(ReadOnlyMemory<byte> raw, RespReplyActionEnum action, int remaining)
        {
            Enqueue(action, remaining, 0);
            _BackendOut.Append(raw.Span);
        }

        private Task<string> StateAsync(ReadOnlyMemory<byte> raw, CancellationToken token)
        {
            _BackendOut.Append(raw.Span);
            return StateAsync(RespReplyActionEnum.State, 1, 0, token);
        }

        private async Task<string> StateAsync(RespReplyActionEnum action, int remaining, int protocol, CancellationToken token)
        {
            // The command that may change the state of the node connection is the last one in the output. Returns the first
            // line of the node's answer. When the node connection ends instead, the token is cancelled.
            TaskCompletionSource<string> waiter = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_Lock)
            {
                _StateWaiter = waiter;
                _Replies.Enqueue(new RespPendingReply { Action = action, Remaining = remaining, Protocol = protocol });
            }

            await FlushBackendAsync(token).ConfigureAwait(false);
            return await AnswerAsync(waiter.Task, token).ConfigureAwait(false);
        }

        private async Task<string> AnswerAsync(Task<string> answer, CancellationToken token)
        {
            try
            {
                return await answer.WaitAsync(TimeSpan.FromMilliseconds(_ReadAheadAfterMs), token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            // A blocking command before this one can hold the answer back for ever, so notice when the client leaves, also
            // after it sent more. A pipeline can wait more than once: the reading of an earlier wait ended with its answer, and
            // goes on from what it read.
            int filled = _ReadAhead == null ? 0 : await _ReadAhead.ConfigureAwait(false);
            if (filled >= 0) _ReadAhead = ReadAheadAsync(filled, answer, token);
            return await answer.WaitAsync(token).ConfigureAwait(false);
        }

        private async Task<int> ReadAheadAsync(int filled, Task answer, CancellationToken token)
        {
            // Reads until the answer has come. A client that leaves, or sends more than one request may hold, ends the
            // connection, so nothing that it sent behind the wait runs. Returns how much _Ahead holds, filled bytes of which
            // were there before, or -1 when the connection ends. A read still under way when the answer comes stays for the
            // next wait or the client loop.
            try
            {
                while (true)
                {
                    if (_Pending == null)
                    {
                        if (_PendingBuffer.Length == 0) _PendingBuffer = new byte[16384];
                        _Pending = _Client.ReadAsync(_PendingBuffer.AsMemory(), token).AsTask();
                    }

                    Task<int> pending = _Pending;
                    if (await Task.WhenAny(pending, answer).ConfigureAwait(false) != pending) return filled;
                    int read = await pending.ConfigureAwait(false);
                    _Pending = null;
                    if (read == 0)
                    {
                        Cancel();
                        return -1;
                    }

                    if (filled + read > _Ahead.Length)
                    {
                        long size = Math.Max(Math.Max(16384L, (long)_Ahead.Length * 2), filled + read);
                        if (size > _Owner.Options.MaxRequestBytes || size > Array.MaxLength)
                        {
                            _Owner.Logging?.Warn(_Header + _ConnectionTag + " closing: more input behind a waiting command than a request may hold");
                            Cancel();
                            return -1;
                        }

                        Array.Resize(ref _Ahead, (int)size);
                    }

                    Buffer.BlockCopy(_PendingBuffer, 0, _Ahead, filled, read);
                    filled += read;
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is OperationCanceledException)
            {
                Cancel();
                return -1;
            }
        }

        private bool Doubt(string command, string answer)
        {
            _Owner.Logging?.Warn(_Header + _ConnectionTag + " closing: the node answered " + command + " with " + RespAscii.Display(Encoding.Latin1.GetBytes(answer)));
            return false;
        }

        private static bool IsError(string answer)
        {
            return answer.StartsWith('-') || answer.StartsWith('!');
        }

        private async Task FlushBackendAsync(CancellationToken token)
        {
            TcpOriginConnection? origin = _Origin;
            if (_BackendOut.Count == 0) return;
            if (origin == null || _Unfit)
            {
                _BackendOut.Reset();
                return;
            }

            await origin.Stream.WriteAsync(_BackendOut.Memory, token).ConfigureAwait(false);
            _BackendOut.Reset();
        }

        private async Task FlushRepliesAsync(CancellationToken token)
        {
            try
            {
                await FlushClientAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException)
            {
                // Keep reading from the node when it still owes refusals to audit.
                lock (_Lock)
                {
                    if (_DenialsOutstanding == 0) throw;
                }

                _ClientGone = true;
            }
        }

        private async Task FlushClientAsync(CancellationToken token)
        {
            if (_ClientGone)
            {
                lock (_Lock)
                {
                    _Out.Reset();
                }

                return;
            }

            await _ClientWriteGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                RespOutputBuffer pending;
                lock (_Lock)
                {
                    if (_Out.Count == 0) return;
                    pending = _Out;
                    _Out = _Spare;
                    _Spare = pending;
                }

                await _Client.WriteAsync(pending.Memory, token).ConfigureAwait(false);
                pending.Reset();
            }
            finally
            {
                _ClientWriteGate.Release();
            }
        }

        private async Task WaitIdleAsync(CancellationToken token)
        {
            while (true)
            {
                TaskCompletionSource waiter;
                lock (_Lock)
                {
                    if (_Replies.Count == 0 || _Origin == null) return;
                    if (_IdleWaiter == null) _IdleWaiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    waiter = _IdleWaiter;
                }

                await waiter.Task.WaitAsync(token).ConfigureAwait(false);
            }
        }

        private async Task CloseWithErrorAsync(string message)
        {
            lock (_Lock)
            {
                _Out.AppendLine((byte)'-', message);
            }

            try
            {
                using (CancellationTokenSource limit = new CancellationTokenSource(2000))
                {
                    await FlushClientAsync(limit.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
            }

            Cancel();
        }

        private async Task DetachBackendAsync()
        {
            TcpOriginConnection? origin = _Origin;
            Task? loop = _BackendTask;
            if (origin == null && loop == null) return;
            _Detaching = true;
            _Origin = null;
            _BackendTask = null;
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

            List<RespScriptRecord> unanswered;
            lock (_Lock)
            {
                unanswered = _Replies.Records(RespReplyActionEnum.ScriptManaged);
                _Replies.Clear();
                _Unconfirmed = 0;
                _Scripts = 0;
                _DenialsOutstanding = 0;
            }

            _Detaching = false;
            foreach (RespScriptRecord record in unanswered)
            {
                ScriptAudit.Managed(_Owner.Audit, record.Context, record.Description + " (the connection ended before the node answered)", null, record.Source);
                await WaitForAuditAsync(record.Context, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private void OnDrain()
        {
            _Draining = true;
            CheckDrain();
        }

        private void CheckDrain()
        {
            if (!_Draining) return;
            bool idle;
            lock (_Lock)
            {
                idle = _Replies.Count == 0 && !_InMulti && !_Handling && _Subscriptions.Total == 0;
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

        private byte[] Verbatim(string text)
        {
            RespOutputBuffer buffer = new RespOutputBuffer();
            RespWire.WriteVerbatim(buffer, "txt", Encoding.UTF8.GetBytes(text), _ClientResp3);
            return buffer.Memory.ToArray();
        }

        private static byte[] Bulk(byte[] value)
        {
            RespOutputBuffer buffer = new RespOutputBuffer();
            buffer.AppendBulk(value);
            return buffer.Memory.ToArray();
        }

        private static byte[] WrongArity(string command)
        {
            return RespWire.Error("ERR wrong number of arguments for '" + command + "' command");
        }

        #endregion
    }
}
