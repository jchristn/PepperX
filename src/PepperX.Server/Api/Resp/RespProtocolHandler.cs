namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Buffers;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Analytics;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Analytics;
    using RedisResp;
    using SyslogLogging;

    /// <summary>
    /// Hosts the Redis RESP protocol surface: framing (the RedisRespServer listener), per-connection state, and
    /// dispatch. Each RESP database index maps to a container. Every data-type, string, bit, HyperLogLog, key,
    /// geo, and stream command is parsed by the shared <see cref="DataTypeCommandParser"/> and run on the mode's
    /// <see cref="IDataTypeEngine"/>, so RESP, REST, WebSockets, and MCP share one implementation per mode;
    /// connection and server commands are answered by <see cref="RespServerCommands"/>. Commands on one
    /// connection run in order on a per-connection pump; replies are written by <see cref="RespReplyWriter"/>.
    /// </summary>
    public sealed class RespProtocolHandler
    {
        #region Internal-Members

        /// <summary>
        /// The command table.
        /// </summary>
        internal RespCommandTable Table => _Table;

        /// <summary>
        /// Open connections of this node.
        /// </summary>
        internal int ConnectionCount => _States.Count;

        /// <summary>
        /// Node-wide counters.
        /// </summary>
        internal RespCommandStatistics Statistics => _Statistics;

        /// <summary>
        /// Application settings (live; <c>CONFIG SET</c> changes them).
        /// </summary>
        internal PepperXSettings Settings => _Settings;

        /// <summary>
        /// The data-type engine.
        /// </summary>
        internal IDataTypeEngine Engine => _Engine;

        /// <summary>
        /// The Memory-mode store, or null in Durable mode.
        /// </summary>
        internal MemoryStore? Store => _Store;

        /// <summary>
        /// Metadata database driver.
        /// </summary>
        internal IMetadataDatabaseDriver Database => _Db;

        /// <summary>
        /// Server mode.
        /// </summary>
        internal ServerModeEnum Mode => _Engine.Mode;

        /// <summary>
        /// When the handler started.
        /// </summary>
        internal DateTime StartedUtc => _StartedUtc;

        /// <summary>
        /// Node id.
        /// </summary>
        internal string NodeId => _NodeId;

        /// <summary>
        /// Open connections.
        /// </summary>
        internal ICollection<RespConnectionState> Connections => _States.Values;

        /// <summary>
        /// The node's pub/sub broker.
        /// </summary>
        internal IPubSubBroker Broker => _Broker;

        /// <summary>
        /// The node's blocking registry.
        /// </summary>
        internal BlockingRegistry Blocking => _Blocking;

        /// <summary>
        /// Scripts of this node, or null when <c>Resp.Scripting.Enabled</c> is false.
        /// </summary>
        internal ScriptService? Scripts => _Scripts?.Service;

        /// <summary>
        /// The scripts and functions that RESP clients use, for the other protocols. Null when <c>Resp.Scripting.Enabled</c> is false.
        /// </summary>
        internal ScriptAccess? SharedScripts => _Scripts;

        /// <summary>
        /// The marker a command returns when it wrote its own frames (subscribe and unsubscribe) or a raw reply.
        /// </summary>
        internal static readonly CommandReply NoReply = CommandReply.Simple("PEPPERX-NO-REPLY");

        /// <summary>
        /// Reply bytes a connection buffers before writing them out mid-pipeline. Replies to a pipeline are written
        /// together once its last queued command has run; this caps the buffer for very long pipelines. Clamped to
        /// 4 KiB to 16 MiB. Default 64 KiB.
        /// </summary>
        public int MaxBufferedOutputBytes
        {
            get
            {
                return _MaxBufferedOutputBytes;
            }
            set
            {
                _MaxBufferedOutputBytes = Math.Clamp(value, 4096, 16777216);
            }
        }

        #endregion

        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        #endregion

        #region Private-Members

        private int _MaxBufferedOutputBytes = 65536;

        private readonly ContainerService _Containers;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;
        private readonly RespSettings _RespSettings;
        private readonly IDataTypeEngine _Engine;
        private readonly MemoryStore? _Store;
        private int _ScopeLimitWarned = 0;
        private readonly LoggingModule? _Logging;
        private readonly string _NodeId;
        private readonly RespCommandTable _Table;
        private AnalyticsHost? _Analytics = null;
        private readonly RespCommandStatistics _Statistics = new RespCommandStatistics();
        private readonly RespServerCommands _Server;
        private readonly RespContainerResolver _Resolver;
        private readonly DateTime _StartedUtc = DateTime.UtcNow;
        private readonly IPubSubBroker _Broker;
        private readonly BlockingRegistry _Blocking;
        private readonly bool _OwnsBroker;
        private readonly bool _OwnsBlocking;
        private readonly TransactionCoordinator _Transactions;
        private readonly RespPubSubCommands _PubSub;
        private readonly RespScriptCommands _ScriptCommands;
        private readonly RespFunctionCommands _FunctionCommands;
        private readonly ScriptAccess? _Scripts = null;
        private readonly ScriptCluster? _ScriptCluster = null;

        private static readonly HashSet<string> _ImmediateInMulti = new HashSet<string>(StringComparer.Ordinal)
        {
            "exec", "discard", "multi", "watch", "quit", "reset", "pepperx.scriptcontext", "pepperx.scriptdenials", "pepperx.snapshot.select"
        };

        private static readonly HashSet<string> _ScriptCommandNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "eval", "eval_ro", "evalsha", "evalsha_ro", "script", "fcall", "fcall_ro", "function", "pepperx.scriptcontext", "pepperx.scriptdenials"
        };

        private readonly ConcurrentDictionary<Guid, RespConnectionState> _States = new ConcurrentDictionary<Guid, RespConnectionState>();
        private readonly ConcurrentDictionary<Guid, RespCommandQueue> _Queues = new ConcurrentDictionary<Guid, RespCommandQueue>();
        private readonly ConcurrentDictionary<string, bool> _KnownContainers = new ConcurrentDictionary<string, bool>();
        private readonly ConcurrentDictionary<string, ScriptContext> _ScriptContexts = new ConcurrentDictionary<string, ScriptContext>(StringComparer.Ordinal);
        private const int _MaxScriptContexts = 1024;
        // The most that Storage.MaxKeyBytes can allow.
        private const int _MaxSampleBytes = 2048;
        private long _NextClientId = 0;

        // Advances whenever a name or an index may mean another container. What a connection resolved before is then not used.
        private long _ContainerGeneration = 0;
        private static readonly CommandReply _ContainerReplaced = CommandReply.Error("ERR the container was replaced");

        private RespListener? _Listener;
        private static readonly List<byte[]> ProtocolErrorMarker = new List<byte[]>();
        private static readonly byte[] Crlf = new byte[] { 13, 10 };
        // Bulk replies this large are sent from the stored bytes rather than copied into the reply buffer. Measured
        // (bench/, value-size sweep): copying wins at 16 KiB, sending directly wins from 256 KiB.
        private const int LargeReplyBytes = 64 * 1024;
        // A shorter reply leaves in one piece.
        private const int MaxStreamedOutputBytes = 1024 * 1024;
        private CancellationTokenSource? _Cts;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the RESP protocol handler.
        /// </summary>
        /// <param name="containers">Container service (creates the container a database index maps to).</param>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="engine">The mode's data-type engine.</param>
        /// <param name="store">The Memory-mode store, or null in Durable mode.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="broker">The node's pub/sub broker, or null for a private in-process one.</param>
        /// <param name="blocking">The node's blocking registry, or null for a private single-node one.</param>
        /// <param name="storage">Extent storage, which gets a copy of the function libraries, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public RespProtocolHandler(ContainerService containers, IMetadataDatabaseDriver db, PepperXSettings settings, IDataTypeEngine engine, MemoryStore? store, LoggingModule? logging, string nodeId = "", IPubSubBroker? broker = null, BlockingRegistry? blocking = null, IExtentStorageDriver? storage = null)
        {
            _OwnsBroker = broker == null;
            _OwnsBlocking = blocking == null;
            _Broker = broker ?? new LocalPubSubBroker();
            _Blocking = blocking ?? new BlockingRegistry(null, null, String.IsNullOrEmpty(nodeId) ? "node" : nodeId, logging);
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _RespSettings = settings.Resp;
            _Engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _Store = store;
            _Logging = logging;
            _NodeId = nodeId ?? String.Empty;
            List<DataTypeCommandSpec> specs = new List<DataTypeCommandSpec>(DataTypeCommandParser.Specs);
            specs.AddRange(ScriptCommandParser.Specs);
            _Table = new RespCommandTable(RespServerCommands.Names, specs, _RespSettings.Scripting.Enabled ? null : _ScriptCommandNames, RespServerCommands.Extensions);
            _Server = new RespServerCommands(this);
            _Resolver = new RespContainerResolver(this);
            _Transactions = new TransactionCoordinator(engine, settings.Resp);
            _PubSub = new RespPubSubCommands(this);
            _ScriptCommands = new RespScriptCommands(this);
            _FunctionCommands = new RespFunctionCommands(this);
            _Containers.MappingChanged += OnContainersChanged;
            _Blocking.ContainersChanged += OnContainersChanged;
            if (!_RespSettings.Scripting.Enabled) return;

            if (db.Scripts != null) _ScriptCluster = new ScriptCluster(db.Events, db.Nodes, _NodeId, logging, settings.Cluster.HeartbeatIntervalSeconds);
            int states = Math.Max(Environment.ProcessorCount, _RespSettings.Scripting.MaxConcurrent);
            ScriptHost host = new ScriptHost(_Table, new RespScriptServer(this, _Server, _PubSub, logging), RespInfoBuilder.RedisVersion, states);
            _Scripts = new ScriptAccess(new ScriptService(host, _RespSettings.Scripting, db.Scripts, _ScriptCluster, db.Functions, storage));
            _Scripts.Service.Admission.Unread.Log = (string message) => logging?.Warn("[RespProtocolHandler] " + message);
            // A script keeps its thread while it computes. With this many more threads at once, scripts cannot hold up the
            // commands of other clients, and the operating system divides the processors between them.
            ThreadPool.GetMinThreads(out int workers, out int completions);
            ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount + states), completions);
            if (store != null) store.BusyReplyThresholdMs = _RespSettings.Scripting.BusyReplyThresholdMs;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Knows which settings <c>CONFIG SET</c> must leave alone, because they have one value for the whole cluster. Null: none.
        /// </summary>
        public SettingsUpdateService? SettingsUpdates { get; set; } = null;

        /// <summary>
        /// The snapshot service for <c>PEPPERX.SNAPSHOT.SELECT</c> (archive/SNAPSHOTS_AND_CLONES_PLAN.md S6), or null where
        /// snapshots are not available.
        /// </summary>
        public SnapshotService? Snapshots { get; set; } = null;

        /// <summary>
        /// Attach analytics (M25.3): every command of the table gets its operation id, and connections record into
        /// the host's recorder from then on.
        /// </summary>
        /// <param name="analytics">Analytics host.</param>
        public void AttachAnalytics(AnalyticsHost analytics)
        {
            ArgumentNullException.ThrowIfNull(analytics);
            foreach (RespCommandSpec spec in _Table.AllWithSubcommands())
            {
                spec.AnalyticsOperationId = analytics.Registry.RegisterRespCommand(spec.Name, spec.AclCategories);
            }
            _Analytics = analytics;
        }

        /// <summary>
        /// RESP clients of this node grouped by library name (<c>CLIENT SETINFO lib-name</c>, or <c>unknown</c>),
        /// with their commands so far.
        /// </summary>
        /// <returns>Library name to connections and commands.</returns>
        internal Dictionary<string, long[]> ClientGroups()
        {
            Dictionary<string, long[]> groups = new Dictionary<string, long[]>(StringComparer.Ordinal);
            foreach (RespConnectionState state in _States.Values)
            {
                string name = String.IsNullOrEmpty(state.LibraryName) ? "unknown" : state.LibraryName;
                long[]? entry;
                if (!groups.TryGetValue(name, out entry))
                {
                    entry = new long[2];
                    groups[name] = entry;
                }
                entry[0]++;
                entry[1] += state.CommandCount;
            }
            return groups;
        }

        /// <summary>
        /// Start the RESP listener.
        /// </summary>
        public void Start()
        {
            _Cts = new CancellationTokenSource();
            if (_ScriptCluster != null) _ScriptCluster.Liveness = Liveness;
            _ScriptCluster?.Start();
            PepperX.Core.Settings.ProxyProtocolSettings proxy = _RespSettings.ProxyProtocol;

            // RedisRespServer's listener with Redis framing. Bulk terminators are validated and the argument count is
            // capped at 1,048,576, as PepperX's own listener did (Redis skips the two bytes after a bulk unchecked and
            // allows up to INT_MAX arguments). Requests are read through the zero-copy RequestReceived event only, so
            // the listener builds no strings, message copies, or legacy event arguments.
            RespListenerSettings listenerSettings = new RespListenerSettings
            {
                Framing = RespFramingEnum.Redis,
                ValidateBulkTerminator = true,
                MaxMultibulkLength = RespRequestParser.MaxArguments,
                MaxBulkLength = RespRequestParser.MaxBulkBytes,
                DecodeValues = false,
                RetainMessageBytes = false,
                NoDelay = true,
                ListenBacklog = 512
            };
            _Listener = new RespListener(_RespSettings.Port, listenerSettings);
            _Listener.ProxyProtocol = new RedisResp.ProxyProtocolSettings
            {
                Enabled = proxy.Enabled,
                TrustedProxies = new List<string>(proxy.TrustedProxies),
                HeaderTimeoutMs = proxy.HeaderTimeoutMs
            };
            _Listener.Logger = (severity, message) => _Logging?.Debug("[RespProtocolHandler] " + message);
            _Listener.ClientConnected += OnClientConnected;
            _Listener.ClientDisconnected += OnClientDisconnected;
            _Listener.RequestReceived += OnRequestReceived;
            _Listener.RequestsParsed += OnRequestsParsed;
            _Listener.ProtocolError += OnProtocolError;
            _Listener.StartAsync().GetAwaiter().GetResult();
        }

        /// <summary>
        /// Stop the RESP listener.
        /// </summary>
        public void Stop()
        {
            try { _Cts?.Cancel(); } catch (Exception) { }
            foreach (RespConnectionState state in _States.Values)
            {
                try { state.Closing.Cancel(); } catch (ObjectDisposedException) { }
            }
            _ScriptCluster?.Dispose();
            _Containers.MappingChanged -= OnContainersChanged;
            _Blocking.ContainersChanged -= OnContainersChanged;
            if (_OwnsBlocking) _Blocking.Dispose();
            if (_OwnsBroker) _Broker.Dispose();
            try { _Listener?.Stop(); } catch (Exception) { }
            _Listener?.Dispose();
            _Cts?.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The container a database index maps to: the container that claims the index, or the default
        /// <c>{prefix}{index}</c> container, created on first use when <paramref name="create"/> is set.
        /// </summary>
        /// <param name="index">Database index.</param>
        /// <param name="create">Whether to create the default container when missing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null when it does not exist and was not created.</returns>
        internal async Task<DataTypeContainer?> ResolveDatabaseAsync(int index, bool create, CancellationToken token)
        {
            Container? mapped = await _Db.Containers.ReadByRespDatabaseIndexAsync(index, token).ConfigureAwait(false);
            if (mapped != null) return new DataTypeContainer(mapped.Id, mapped.Name, index);

            string name = _RespSettings.ContainerPrefix + index;
            Container? existing = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (existing == null && create)
            {
                try
                {
                    await _Containers.CreateAsync(new ContainerCreateRequest { Name = name }, token).ConfigureAwait(false);
                }
                catch (PepperXException)
                {
                    // Created concurrently by another connection.
                }
                existing = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            }
            if (existing == null) return null;
            _KnownContainers[existing.Name] = true;
            return new DataTypeContainer(existing.Id, existing.Name, index);
        }

        /// <summary>
        /// The container a name selects (<c>PEPPERX.SELECT</c>), created on first use when <paramref name="create"/>
        /// is set, under the same rules as the default <c>{prefix}{index}</c> containers. Its database index is the
        /// one it claims, or the default index its name encodes when no other container claims that index, or none.
        /// </summary>
        /// <param name="name">Container name, already validated.</param>
        /// <param name="create">Whether to create the container when missing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null when it does not exist and was not created.</returns>
        internal async Task<DataTypeContainer?> ResolveContainerAsync(string name, bool create, CancellationToken token)
        {
            Container? existing = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (existing == null && create)
            {
                try
                {
                    await _Containers.CreateAsync(new ContainerCreateRequest { Name = name }, token).ConfigureAwait(false);
                }
                catch (PepperXException)
                {
                    // Created concurrently by another connection.
                }
                existing = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            }
            if (existing == null) return null;
            _KnownContainers[existing.Name] = true;

            int? index = existing.RespDatabaseIndex;
            if (!index.HasValue && existing.Name.StartsWith(_RespSettings.ContainerPrefix, StringComparison.Ordinal))
            {
                // A default container selected by name ("resp3") behaves as SELECT 3 does, unless another container
                // claims index 3 (SELECT 3 then reaches that one, and "resp3" has no index).
                string suffix = existing.Name.Substring(_RespSettings.ContainerPrefix.Length);
                int parsed;
                if (Int32.TryParse(suffix, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out parsed)
                    && parsed.ToString(System.Globalization.CultureInfo.InvariantCulture) == suffix
                    && parsed < _RespSettings.DatabaseCount)
                {
                    Container? claimed = await _Db.Containers.ReadByRespDatabaseIndexAsync(parsed, token).ConfigureAwait(false);
                    if (claimed == null || String.Equals(claimed.Id, existing.Id, StringComparison.Ordinal)) index = parsed;
                }
            }
            return new DataTypeContainer(existing.Id, existing.Name, index);
        }

        /// <summary>
        /// The container of the connection's selection (a container selected by name, else the selected database),
        /// created on first use and cached per connection until a container is deleted or an index moves.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Container.</returns>
        internal ValueTask<DataTypeContainer> CurrentContainerAsync(RespConnectionState state, CancellationToken token)
        {
            // The cached container is returned without an async state machine or a Task (M21: hot path).
            if (state.ResolvedGeneration == Volatile.Read(ref _ContainerGeneration) && state.ResolvedForIndex == state.DatabaseIndex && ReferenceEquals(state.ResolvedForName, state.ContainerName) && state.ResolvedContainer != null) return new ValueTask<DataTypeContainer>(state.ResolvedContainer);
            return ResolveCurrentContainerAsync(state, token);
        }

        private async ValueTask<DataTypeContainer> ResolveCurrentContainerAsync(RespConnectionState state, CancellationToken token)
        {
            string? name = state.ContainerName;
            int index = state.DatabaseIndex;
            // Read first: a delete during the lookups then makes the next command look again.
            long generation = Volatile.Read(ref _ContainerGeneration);
            DataTypeContainer? container;
            // A delete between creating the container and reading it leaves nothing, so the lookup has a second try.
            if (name != null)
            {
                container = await ResolveContainerAsync(name, true, token).ConfigureAwait(false)
                    ?? await ResolveContainerAsync(name, true, token).ConfigureAwait(false);
                if (container == null) throw new CommandException("ERR the container " + name + " could not be created");
            }
            else
            {
                container = await ResolveDatabaseAsync(index, true, token).ConfigureAwait(false)
                    ?? await ResolveDatabaseAsync(index, true, token).ConfigureAwait(false);
                if (container == null) throw new CommandException("ERR the container for database " + index + " could not be created");
            }
            state.ResolvedContainer = container;
            state.ResolvedForIndex = index;
            state.ResolvedForName = name;
            state.ResolvedGeneration = generation;
            return container;
        }

        /// <summary>
        /// The engine context for a command on a connection.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Context.</returns>
        internal async ValueTask<DataTypeContext> ContextAsync(RespConnectionState state, CancellationToken token)
        {
            DataTypeContainer container = await CurrentContainerAsync(state, token).ConfigureAwait(false);
            DataTypeContext context = new DataTypeContext(container);
            context.Source = CommandSourceEnum.Resp;
            context.ShareClient = String.Empty;
            context.ReplyProtocol = state.Resp3 ? ReplyProtocolEnum.Resp3 : ReplyProtocolEnum.Resp2;
            context.NoTouch = state.NoTouch;
            context.ContainerResolver = _Resolver;
            context.SharesBuffers = true;
            context.Scripts = state.ScriptAccess ?? _Scripts;
            return context;
        }

        /// <summary>
        /// Run one command on a connection and return its reply, counting it in the statistics. Errors become error
        /// replies with Redis's text. Applies the RESP2 subscribed-mode rules and <c>MULTI</c> queuing; returns
        /// <see cref="NoReply"/> when the command wrote its own frames.
        /// </summary>
        /// <param name="args">Command and arguments as raw bytes.</param>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        internal async ValueTask<CommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            RespCommandSpec? target;
            CommandReply? rejected = Resolve(args, out target);
            if (state.Analytics != null) state.Analytics.Spec = target;
            if (rejected != null)
            {
                if (String.Equals(Encoding.UTF8.GetString(args[0]), "exec", StringComparison.OrdinalIgnoreCase))
                {
                    // Redis rejects a malformed EXEC as an abort, with or without MULTI, and discards the transaction.
                    if (state.Transaction.InMulti) state.Transaction.Reset();
                    state.Queued.Clear();
                    string message = rejected.AsString() ?? String.Empty;
                    if (message.StartsWith("ERR ", StringComparison.Ordinal)) message = message.Substring(4);
                    return CommandReply.Error("EXECABORT Transaction discarded because of: " + message);
                }
                if (state.Transaction.InMulti) state.Transaction.QueueFailed = true;
                return rejected;
            }

            string name = target!.Name;
            string top = TopName(name);

            if (!state.Resp3 && state.Subscriber != null && state.Subscriber.TotalCount > 0 && !RespPubSubCommands.AllowedWhileSubscribed.Contains(top))
            {
                return Reject(name, RespPubSubCommands.NotAllowedWhileSubscribed(name));
            }

            if (state.Transaction.InMulti && !_ImmediateInMulti.Contains(top))
            {
                string? limit = _Transactions.QueueLimitError(state.Queued.Count);
                if (limit != null)
                {
                    state.Transaction.QueueFailed = true;
                    return Reject(name, limit);
                }
                if (target.IsDenyOom && _Store != null && !await HasMemoryForAsync(state.Transaction, token).ConfigureAwait(false))
                {
                    _Store.Statistics.RecordOomRejection();
                    state.Transaction.QueueFailed = true;
                    return Reject(name, RedisErrors.OutOfMemory);
                }
                state.Queued.Add(args);
                return CommandReply.Queued;
            }

            return await RunAsync(target, args, state, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Count a command that a script called. The script is the request, so this adds nothing to the request totals.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="source">Protocol of the script's caller.</param>
        /// <param name="containerId">Container.</param>
        internal void RecordScriptCommand(RespCommandSpec spec, IReadOnlyList<byte[]> args, CommandSourceEnum source, string containerId)
        {
            AnalyticsRecorder? recorder = _Analytics?.Recorder;
            if (recorder == null || !recorder.Enabled) return;
            recorder.RecordDimension(AnalyticsDimensionKindEnum.ScriptCommand, ProtocolOf(source), spec.Name);
            byte[]? key = SampleScriptKey(spec, args);
            if (key != null) recorder.RecordKey(containerId, key);
        }

        /// <summary>
        /// Count commands that scripts called, all at once.
        /// </summary>
        /// <param name="tally">The calls.</param>
        internal void RecordScriptCommands(ScriptCommandTally tally)
        {
            AnalyticsRecorder? recorder = _Analytics?.Recorder;
            if (recorder == null || !recorder.Enabled) return;
            recorder.RecordDimension(AnalyticsDimensionKindEnum.ScriptCommand, ProtocolOf(tally.Source), tally.Spec.Name, tally.Calls + tally.Rejected);
            foreach (byte[] key in tally.Keys) recorder.RecordKey(tally.ContainerId, key);
        }

        /// <summary>
        /// The key of a command that a script called, when the analytics want it as a sample.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>Key, or null.</returns>
        internal byte[]? SampleScriptKey(RespCommandSpec spec, IReadOnlyList<byte[]> args)
        {
            AnalyticsRecorder? recorder = _Analytics?.Recorder;
            // Nothing is stored under a key that is too long, and a sample would keep all of it.
            if (recorder == null || spec.KeySpecs.Count == 0 || args.Count < 2 || args[1].Length > _MaxSampleBytes || !recorder.CaptureKeys || !recorder.ShouldSampleKey()) return null;
            return args[1];
        }

        /// <summary>
        /// Make room for a script. Redis evicts before every command; a script cannot, because it holds its container.
        /// </summary>
        internal void MakeRoomForScript()
        {
            if (_Store != null) HasMemoryFor();
        }

        /// <summary>
        /// Load the function libraries of <c>Resp.Scripting.FunctionDirectory</c>. Call this before <see cref="Start"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="InvalidOperationException">The directory or a file in it is not valid.</exception>
        internal async Task LoadFunctionDirectoryAsync(CancellationToken token)
        {
            string directory = _RespSettings.Scripting.FunctionDirectory;
            if (_Scripts == null || directory.Length == 0) return;
            if (_Store == null)
            {
                _Logging?.Warn("[RespProtocolHandler] Resp.Scripting.FunctionDirectory is ignored: in Durable mode libraries survive a restart");
                return;
            }
            int loaded = await _Scripts.Service.LoadDirectoryAsync(_Scripts, directory, token).ConfigureAwait(false);
            _Logging?.Info("[RespProtocolHandler] loaded " + loaded + " function libraries from " + directory);
        }

        /// <summary>
        /// What a connection may do with scripts.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <returns>Access.</returns>
        /// <exception cref="InvalidOperationException">Scripts are off, so no script command can get here.</exception>
        internal ScriptAccess ScriptAccessFor(RespConnectionState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            return state.ScriptAccess ?? _Scripts ?? throw new InvalidOperationException("Scripts are off.");
        }

        /// <summary>
        /// The pub/sub side of a connection, created (with queued output) on first use.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <returns>Subscriber.</returns>
        internal RespSubscriber SubscriberFor(RespConnectionState state)
        {
            if (state.Subscriber == null)
            {
                if (state.Outbound == null) AttachOutbound(state);
                state.Subscriber = new RespSubscriber(state, state.Outbound!);
            }
            return state.Subscriber;
        }

        /// <summary>
        /// The context for a command in a given database or named container (a queued command after a queued
        /// <c>SELECT</c> or <c>PEPPERX.SELECT</c>).
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <param name="databaseIndex">Database index, used when <paramref name="containerName"/> is null.</param>
        /// <param name="containerName">Container selected by name, or null for the database index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Context.</returns>
        internal async ValueTask<DataTypeContext> ContextAsync(RespConnectionState state, int databaseIndex, string? containerName, CancellationToken token)
        {
            bool current = containerName != null
                ? String.Equals(containerName, state.ContainerName, StringComparison.Ordinal)
                : state.ContainerName == null && databaseIndex == state.DatabaseIndex;
            if (current) return await ContextAsync(state, token).ConfigureAwait(false);
            DataTypeContainer? container;
            if (containerName != null)
            {
                container = await ResolveContainerAsync(containerName, true, token).ConfigureAwait(false);
                if (container == null) throw new CommandException("ERR the container " + containerName + " could not be created");
            }
            else
            {
                container = await ResolveDatabaseAsync(databaseIndex, true, token).ConfigureAwait(false);
                if (container == null) throw new CommandException("ERR the container for database " + databaseIndex + " could not be created");
            }
            DataTypeContext context = new DataTypeContext(container);
            context.Source = CommandSourceEnum.Resp;
            context.ShareClient = String.Empty;
            context.ReplyProtocol = state.Resp3 ? ReplyProtocolEnum.Resp3 : ReplyProtocolEnum.Resp2;
            context.NoTouch = state.NoTouch;
            context.ContainerResolver = _Resolver;
            context.SharesBuffers = true;
            context.Scripts = state.ScriptAccess ?? _Scripts;
            return context;
        }

        #endregion

        #region Private-Methods-Dispatch

        private CommandReply? Resolve(IReadOnlyList<byte[]> args, out RespCommandSpec? target)
        {
            target = null;
            // Upper-cased through the bounded name cache: no string per command (the table ignores case).
            string name = RespCommandNames.Upper(args[0]);
            RespCommandSpec? spec = name.IndexOf('|') >= 0 ? null : _Table.Find(name);
            if (spec == null)
            {
                List<string> rest = new List<string>();
                for (int i = 1; i < args.Count; i++) rest.Add(Encoding.UTF8.GetString(args[i]));
                return Reject(null, RedisErrors.UnknownCommand(Encoding.UTF8.GetString(args[0]), rest));
            }

            if (!spec.AcceptsArgumentCount(args.Count)) return Reject(spec.Name, ArityError(spec.Name));

            target = spec;
            if (spec.Subcommands.Count > 0 && args.Count >= 2)
            {
                string subName = Encoding.UTF8.GetString(args[1]);
                RespCommandSpec? sub = spec.FindSubcommand(subName);
                if (sub == null)
                {
                    target = null;
                    return Reject(spec.Name, RedisErrors.UnknownSubcommand(subName, spec.Name));
                }
                if (!sub.AcceptsArgumentCount(args.Count))
                {
                    target = null;
                    return Reject(sub.Name, ArityError(sub.Name));
                }
                target = sub;
            }
            return null;
        }

        private static string TopName(string name)
        {
            int bar = name.IndexOf('|');
            return bar < 0 ? name : name.Substring(0, bar);
        }

        private async ValueTask<CommandReply> RunAsync(RespCommandSpec target, IReadOnlyList<byte[]> args, RespConnectionState state, bool inExec, CancellationToken token)
        {
            state.LastCommand = target.Name;
            state.LastCommandUtc = DateTime.UtcNow;
            state.CommandCount++;

            if (!inExec && target.IsDenyOom && _Store != null && !await HasMemoryForAsync(null, token).ConfigureAwait(false))
            {
                _Store.Statistics.RecordOomRejection();
                return Reject(target.Name, RedisErrors.OutOfMemory);
            }

            long start = Stopwatch.GetTimestamp();
            CommandReply reply;
            try
            {
                switch (target.Name)
                {
                    case "multi" when state.Snapshot != null:
                    case "watch" when state.Snapshot != null:
                        reply = CommandReply.Error("ERR " + target.Name.ToUpperInvariant() + " is not available in a snapshot session");
                        break;
                    case "multi":
                        reply = Multi(state);
                        break;
                    case "exec":
                        reply = await ExecAsync(state, token).ConfigureAwait(false);
                        break;
                    case "discard":
                        reply = Discard(state);
                        break;
                    case "watch":
                        reply = await WatchAsync(args, state, token).ConfigureAwait(false);
                        break;
                    case "unwatch":
                        state.Transaction.Unwatch();
                        reply = CommandReply.Ok;
                        break;
                    case "subscribe":
                    case "psubscribe":
                    case "ssubscribe":
                    case "unsubscribe":
                    case "punsubscribe":
                    case "sunsubscribe":
                    case "publish":
                    case "spublish":
                    case "pubsub|channels":
                    case "pubsub|shardchannels":
                    case "pubsub|numsub":
                    case "pubsub|shardnumsub":
                    case "pubsub|numpat":
                    case "pubsub|help":
                        reply = await _PubSub.ExecuteAsync(target.Name, args, state, token).ConfigureAwait(false);
                        break;
                    case "client|unblock":
                        reply = ClientUnblock(args);
                        break;
                    case "ping":
                        if (!state.Resp3 && args.Count <= 2 && state.Subscriber != null && state.Subscriber.TotalCount > 0)
                        {
                            // RESP2 subscribed mode answers PING as a pub/sub frame.
                            reply = CommandReply.Arr(CommandReply.Bulk("pong"), CommandReply.Bulk(args.Count > 1 ? args[1] : Array.Empty<byte>()));
                        }
                        else
                        {
                            reply = await _Server.ExecuteAsync(target, args, state, token).ConfigureAwait(false);
                        }
                        break;
                    case "reset":
                        ResetConnection(state);
                        reply = await _Server.ExecuteAsync(target, args, state, token).ConfigureAwait(false);
                        break;
                    case "pepperx.scriptcontext":
                        state.ScriptAccess = RestrictedAccess(args[1]);
                        reply = CommandReply.Ok;
                        break;
                    case "pepperx.scriptdenials":
                        reply = Denials(state);
                        break;
                    case "script":
                    case "script|load":
                    case "script|exists":
                    case "script|flush":
                    case "script|kill":
                    case "script|debug":
                    case "script|help":
                        reply = await _ScriptCommands.ExecuteAsync(target, args, state, token).ConfigureAwait(false);
                        break;
                    case "function":
                    case "function|load":
                    case "function|delete":
                    case "function|list":
                    case "function|stats":
                    case "function|kill":
                    case "function|flush":
                    case "function|dump":
                    case "function|restore":
                    case "function|help":
                        reply = await _FunctionCommands.ExecuteAsync(target, args, state, token).ConfigureAwait(false);
                        break;
                    default:
                        if (target.IsServerCommand)
                        {
                            reply = await _Server.ExecuteAsync(target, args, state, token).ConfigureAwait(false);
                        }
                        else
                        {
                            reply = await RunDataTypeAsync(target, args, state, inExec, token).ConfigureAwait(false);
                        }
                        break;
                }
            }
            catch (CommandException ex)
            {
                reply = CommandReply.Error(ex.Message);
            }
            catch (Exception ex) when (KeyCommandErrors.IsKeyError(ex))
            {
                // F14, F15, as Redis words a refused argument.
                reply = CommandReply.Error(KeyCommandErrors.TextOf(ex)!);
            }
            catch (InsufficientStorageException ex)
            {
                // Redis replies to a write refused at maxmemory with the OOM error class, not ERR.
                reply = CommandReply.Error(ex.Message.StartsWith("OOM ", StringComparison.Ordinal) ? ex.Message : RedisErrors.OutOfMemory);
            }
            catch (ContainerNotFoundException)
            {
                // A script or a transaction, which do not run twice. The next command uses the new container.
                ForgetContainer(state);
                throw;
            }

            long micros = (long)Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            bool failed = reply.IsError;
            _Statistics.RecordCall(target.Name, micros, failed);
            if (failed) _Statistics.RecordError(reply.AsString() ?? String.Empty);
            return reply;
        }

        private async ValueTask<CommandReply> RunDataTypeAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, RespConnectionState state, bool inExec, CancellationToken token)
        {
            DataTypeCommand command = Parse(spec, args);
            if (state.Snapshot != null)
            {
                // PEPPERX.SNAPSHOT.SELECT (S6): reads come from the snapshot and writes answer READONLY.
                if (command is ScriptCommand) return CommandReply.Error("ERR scripts are not available in a snapshot session");
                DataTypeContext view = new DataTypeContext(new DataTypeContainer("snapshot-view", "snapshot-view"));
                view.Source = CommandSourceEnum.Resp;
                view.ReplyProtocol = state.Resp3 ? ReplyProtocolEnum.Resp3 : ReplyProtocolEnum.Resp2;
                return await state.Snapshot.ExecuteAsync(command, view, token).ConfigureAwait(false);
            }
            DataTypeContext context = await ContextAsync(state, token).ConfigureAwait(false);
            context.CanBlock = !inExec;
            if (command is ScriptCommand) return await RunScriptAsync(command, context, state, token).ConfigureAwait(false);
            CommandReply reply;
            try
            {
                reply = await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);
            }
            catch (ContainerNotFoundException)
            {
                // The container was deleted after this connection resolved it, and nothing was applied.
                ForgetContainer(state);
                context = await ContextAsync(state, token).ConfigureAwait(false);
                context.CanBlock = !inExec;
                reply = await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);
            }
            if (inExec || !command.IsBlockingMiss(reply)) return reply;
            return await BlockAsync(command, context, state, token).ConfigureAwait(false);
        }

        // For a delete that no message has told of yet: the node's other connections need to look again too.
        private void ForgetContainer(RespConnectionState state)
        {
            Interlocked.CompareExchange(ref _ContainerGeneration, state.ResolvedGeneration + 1, state.ResolvedGeneration);
        }

        private void OnContainersChanged(string? containerId)
        {
            Interlocked.Increment(ref _ContainerGeneration);
            _Blocking.SignalContainer(containerId);
        }

        // Never creates the container, unlike CurrentContainerAsync.
        private Task<DataTypeContainer?> FindCurrentContainerAsync(RespConnectionState state, CancellationToken token)
        {
            return state.ContainerName != null
                ? ResolveContainerAsync(state.ContainerName, false, token)
                : ResolveDatabaseAsync(state.DatabaseIndex, false, token);
        }

        private async Task<CommandReply> BlockAsync(DataTypeCommand command, DataTypeContext context, RespConnectionState state, CancellationToken token)
        {
            long start = Stopwatch.GetTimestamp();
            double timeout = command.BlockTimeoutSeconds ?? 0;
            long generation = state.ResolvedGeneration;
            BlockingRequest request = new BlockingRequest { TimeoutSeconds = timeout };
            bool exists = true;
            while (true)
            {
                CommandReply reply = await BlockInContainerAsync(command, context, request, exists, generation, state, token).ConfigureAwait(false);
                if (!ReferenceEquals(reply, _ContainerReplaced)) return reply;

                // Wait on in the container that the selection means now. A deleted container is not created again for a waiter:
                // the wait goes on until another client creates it.
                generation = Volatile.Read(ref _ContainerGeneration);
                DataTypeContainer? container = await FindCurrentContainerAsync(state, token).ConfigureAwait(false);
                exists = container != null;
                if (container != null) context = context.Clone(container);
                request = new BlockingRequest { Arrival = request.Arrival };
                if (timeout > 0) request.TimeoutSeconds = Math.Max(0.001, timeout - Stopwatch.GetElapsedTime(start).TotalSeconds);
            }
        }

        private async Task<CommandReply> BlockInContainerAsync(DataTypeCommand command, DataTypeContext context, BlockingRequest request, bool exists, long generation, RespConnectionState state, CancellationToken token)
        {
            bool move = command.Name == "BLMOVE" || command.Name == "BRPOPLPUSH" || command.Name == "BLMOVEM";
            bool serveAll = command.Spec.Family == DataTypeFamilyEnum.Stream || command.Name == "TS.READ";
            request.ClientId = state.Id;
            // While the container does not exist, each waiter has to find out by itself that it exists again.
            request.ServeAllOnSignal = serveAll || !exists;
            request.Attempt = async ct =>
            {
                DataTypeContext target = context;
                bool replaced = false;
                long now = Volatile.Read(ref _ContainerGeneration);
                if (!exists || now != generation)
                {
                    DataTypeContainer? current = await FindCurrentContainerAsync(state, ct).ConfigureAwait(false);
                    replaced = !String.Equals(current?.Id, exists ? context.Container.Id : null, StringComparison.Ordinal);
                    if (current == null) return replaced ? _ContainerReplaced : null;
                    generation = now;
                    // Tried here, where the waiters take turns, so that they keep their order.
                    if (replaced) target = context.Clone(current);
                }

                CommandReply? served = await RetryBlockedAsync(command, target, move, ct).ConfigureAwait(false);
                return served ?? (replaced ? _ContainerReplaced : null);
            };
            foreach (string key in command.Keys) request.Keys.Add(new DataTypeLockKey(exists ? context.Container.Id : BlockingRegistry.NoContainer, key));

            BlockingResult result;
            state.Blocked = true;
            try
            {
                using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, state.Closing.Token))
                {
                    result = await _Blocking.BlockAsync(request, linked.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                state.Blocked = false;
            }

            switch (result.Outcome)
            {
                case BlockingOutcomeEnum.Served:
                    return result.Reply!;
                case BlockingOutcomeEnum.UnblockedError:
                    return CommandReply.Error("UNBLOCKED client unblocked via CLIENT UNBLOCK");
                case BlockingOutcomeEnum.Cancelled:
                    state.LeftWhileBlocked = state.Closing.IsCancellationRequested;
                    return NoReply;
                default:
                    if (command.Name == "TS.READ")
                    {
                        DataTypeContext flush = context.Clone();
                        flush.BlockTimedOut = true;
                        return await command.ExecuteAsync(_Engine, flush, token).ConfigureAwait(false);
                    }
                    // Redis answers every timed-out list, sorted-set, and stream wait with a null array, even
                    // BLMOVE and BRPOPLPUSH, whose immediate miss is a null bulk string.
                    return CommandReply.NilArray;
            }
        }

        // One try of a waiting command: its reply, or null to wait on.
        private async Task<CommandReply?> RetryBlockedAsync(DataTypeCommand command, DataTypeContext context, bool move, CancellationToken ct)
        {
            CommandReply retry;
            try
            {
                retry = await command.ExecuteAsync(_Engine, context, ct).ConfigureAwait(false);
            }
            catch (CommandException ex) when (!(ex is ScriptBusyException))
            {
                retry = CommandReply.Error(ex.Message);
            }
            catch (InsufficientStorageException)
            {
                retry = CommandReply.Error(RedisErrors.OutOfMemory);
            }
            if (command.IsBlockingMiss(retry))
            {
                // Redis flushes a TS.READ waiter whose series is deleted with the (empty) reply.
                if (command.Name == "TS.READ" && await KeyTypeAsync(context, command.Keys[0], ct).ConfigureAwait(false) == "none") return CommandReply.EmptyArray;
                return null;
            }
            // Redis re-runs a waiter only when one of its keys holds the type it waits for; the re-run can
            // then fail on an earlier key of another type (WRONGTYPE). A key that merely turned into another
            // type keeps the client waiting; a move's destination of the wrong type is always reported.
            if (retry.IsError && !move && (retry.AsString() ?? String.Empty).StartsWith("WRONGTYPE", StringComparison.Ordinal))
            {
                string? wanted = WaitedType(command);
                if (wanted == null) return null;
                foreach (string key in command.Keys)
                {
                    if (await KeyTypeAsync(context, key, ct).ConfigureAwait(false) == wanted) return retry;
                }
                return null;
            }
            return retry;
        }

        private static string? WaitedType(DataTypeCommand command)
        {
            switch (command.Spec.Family)
            {
                case DataTypeFamilyEnum.List:
                    return "list";
                case DataTypeFamilyEnum.SortedSet:
                    return "zset";
                case DataTypeFamilyEnum.Stream:
                    return "stream";
                default:
                    return null;
            }
        }

        private async Task<string> KeyTypeAsync(DataTypeContext context, string key, CancellationToken token)
        {
            List<byte[]> args = new List<byte[]> { Encoding.UTF8.GetBytes("TYPE"), RedisKeyCodec.Encode(key) };
            DataTypeContext probe = context.Clone();
            probe.NoTouch = true;
            CommandReply reply = await DataTypeCommandParser.Parse(ToMemory(args)).ExecuteAsync(_Engine, probe, token).ConfigureAwait(false);
            return reply.AsString() ?? "none";
        }

        private CommandReply ClientUnblock(IReadOnlyList<byte[]> args)
        {
            long id;
            if (!Int64.TryParse(Encoding.UTF8.GetString(args[2]), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out id)) return CommandReply.Error(RedisErrors.NotInteger);
            bool error = false;
            if (args.Count > 3)
            {
                string option = Encoding.UTF8.GetString(args[3]);
                if (String.Equals(option, "ERROR", StringComparison.OrdinalIgnoreCase)) error = true;
                else if (!String.Equals(option, "TIMEOUT", StringComparison.OrdinalIgnoreCase)) return CommandReply.Error("ERR CLIENT UNBLOCK reason should be TIMEOUT or ERROR");
            }
            return CommandReply.Int(_Blocking.Unblock(id, error) ? 1 : 0);
        }

        private static CommandReply Multi(RespConnectionState state)
        {
            if (state.Transaction.InMulti) return CommandReply.Error("ERR MULTI calls can not be nested");
            state.Transaction.InMulti = true;
            state.Transaction.QueueFailed = false;
            state.Queued.Clear();
            return CommandReply.Ok;
        }

        private static CommandReply Discard(RespConnectionState state)
        {
            if (!state.Transaction.InMulti) return CommandReply.Error("ERR DISCARD without MULTI");
            state.Queued.Clear();
            state.Transaction.EndMulti();
            state.Transaction.Unwatch();
            DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeDiscarded);
            return CommandReply.Ok;
        }

        private static DataTypeCommand Parse(RespCommandSpec spec, IReadOnlyList<byte[]> args)
        {
            // The scripts' table entries are not in the parser's own table, which REST, WebSockets, and MCP use too.
            if (spec.DataTypeSpec != null && spec.DataTypeSpec.Family == DataTypeFamilyEnum.Script) return spec.DataTypeSpec.Parse(new CommandArguments(ToMemory(args), true));
            return DataTypeCommandParser.Parse(ToMemory(args), true);
        }

        private async Task<CommandReply> RunScriptAsync(DataTypeCommand command, DataTypeContext context, RespConnectionState state, CancellationToken token)
        {
            MakeRoomForScript();
            UseScriptDatabases(context);
            context.Closing = state.Closing.Token;
            context.ScriptReplies = state.ScriptReplies ??= new ScriptReplyMemory();
            // The connection's reader goes on, so that it notices when the client leaves.
            await Task.Yield();
            return await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);
        }

        // Other commands of the connection keep the databases of the server.
        private static void UseScriptDatabases(DataTypeContext context)
        {
            if (context.Scripts?.Resolver != null) context.ContainerResolver = context.Scripts.Resolver;
        }

        private ScriptAccess RestrictedAccess(byte[] json)
        {
            // Many connections of a tenant send the same context.
            string hash = Convert.ToHexStringLower(SHA256.HashData(json));
            if (!_ScriptContexts.TryGetValue(hash, out ScriptContext? context))
            {
                context = ScriptContext.Parse(json);
                int slots = _Scripts!.Service.Admission.MaxConcurrent;
                if (slots > 1 && (context.MaxConcurrent == 0 || context.MaxConcurrent >= slots) && Interlocked.Exchange(ref _ScopeLimitWarned, 1) == 0)
                {
                    _Logging?.Warn("[RespProtocolHandler] a proxy lets one scope run " + (context.MaxConcurrent == 0 ? "any number of" : context.MaxConcurrent.ToString(CultureInfo.InvariantCulture)) + " scripts at once, and this node runs " + slots + " in all (Resp.Scripting.MaxConcurrent). One scope gets at most " + (slots - 1) + ", so that another can run one. Lower the proxy's limit or raise the node's");
                }

                if (_ScriptContexts.Count >= _MaxScriptContexts) _ScriptContexts.Clear();
                _ScriptContexts[hash] = context;
            }
            return new ScriptAccess(_Scripts!.Service, context, context.Databases == null ? null : new RespScriptContextResolver(this, context.Databases), new ScriptDenials());
        }

        private static CommandReply Denials(RespConnectionState state)
        {
            List<CommandReply> replies = new List<CommandReply>();
            foreach (ScriptDenial denial in state.ScriptAccess?.Denials?.Take() ?? new List<ScriptDenial>())
                replies.Add(CommandReply.Arr(CommandReply.Bulk(denial.Command), CommandReply.Bulk(denial.Script), CommandReply.Int(denial.Count)));
            return CommandReply.Arr(replies);
        }

        private async Task<CommandReply> WatchAsync(IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            if (state.Transaction.InMulti) return CommandReply.Error("ERR WATCH inside MULTI is not allowed");
            List<string> keys = new List<string>(args.Count - 1);
            for (int i = 1; i < args.Count; i++) keys.Add(RedisKeyCodec.Decode(args[i]));
            long generation = Volatile.Read(ref _ContainerGeneration);
            DataTypeContext context = await ContextAsync(state, token).ConfigureAwait(false);
            if (state.Transaction.Watches.Count == 0) state.WatchGeneration = generation;
            await _Transactions.WatchAsync(state.Transaction, context, keys, token).ConfigureAwait(false);
            return CommandReply.Ok;
        }

        private async Task<bool> WatchedContainerGoneAsync(RespConnectionState state, CancellationToken token)
        {
            // The versions say nothing then: a key that was missing in the old container is missing there still.
            if (state.Transaction.Watches.Count == 0 || state.WatchGeneration == Volatile.Read(ref _ContainerGeneration)) return false;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (DataTypeWatch watch in state.Transaction.Watches)
            {
                if (seen.Add(watch.Container.Id) && await _Db.Containers.ReadByIdAsync(watch.Container.Id, token).ConfigureAwait(false) == null) return true;
            }
            return false;
        }

        private async Task<CommandReply> ExecAsync(RespConnectionState state, CancellationToken token)
        {
            if (!state.Transaction.InMulti) return CommandReply.Error("ERR EXEC without MULTI");
            List<IReadOnlyList<byte[]>> queued = new List<IReadOnlyList<byte[]>>(state.Queued);
            state.Queued.Clear();

            if (state.Transaction.QueueFailed)
            {
                state.Transaction.EndMulti();
                state.Transaction.Unwatch();
                DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeExecAborted);
                return CommandReply.Error(TransactionCoordinator.ExecAbortError);
            }

            if (await WatchedContainerGoneAsync(state, token).ConfigureAwait(false))
            {
                state.Transaction.EndMulti();
                state.Transaction.Unwatch();
                DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeWatchAborted);
                return CommandReply.NilArray;
            }

            // A transaction with a denyoom command is refused as a whole while memory is over the limit.
            if (_Store != null)
            {
                foreach (IReadOnlyList<byte[]> q in queued)
                {
                    RespCommandSpec? spec;
                    if (Resolve(q, out spec) == null && spec != null && spec.IsDenyOom && !await HasMemoryForAsync(state.Transaction, token).ConfigureAwait(false))
                    {
                        _Store.Statistics.RecordOomRejection();
                        state.Transaction.EndMulti();
                        state.Transaction.Unwatch();
                        DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeExecAborted);
                        return CommandReply.Error("EXECABORT Transaction discarded because of: " + RedisErrors.OutOfMemory.Substring(0));
                    }
                }
            }

            // Build the engine batch. Data-type commands run inside the engine's transaction; connection and server
            // commands (PING, SELECT, PUBLISH, SUBSCRIBE, ...) run in order once it has committed. A queued SELECT
            // moves later commands to its database, and a queued PEPPERX.SELECT to its container.
            List<DataTypeTransactionEntry> entries = new List<DataTypeTransactionEntry>();
            List<int> slotEntry = new List<int>(queued.Count);
            List<CommandReply?> slotReply = new List<CommandReply?>(queued.Count);
            List<RespCommandSpec?> slotSpec = new List<RespCommandSpec?>(queued.Count);
            int database = state.DatabaseIndex;
            string? containerName = state.ContainerName;
            bool hasScripts = false;
            foreach (IReadOnlyList<byte[]> q in queued)
            {
                RespCommandSpec? spec;
                CommandReply? error = Resolve(q, out spec);
                if (error != null || spec == null)
                {
                    slotEntry.Add(-1);
                    slotReply.Add(error ?? CommandReply.Error("ERR unknown command"));
                    slotSpec.Add(null);
                    continue;
                }

                if (spec.IsServerCommand)
                {
                    if (spec.Name == "select")
                    {
                        long index;
                        if (Int64.TryParse(Encoding.UTF8.GetString(q[1]), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out index)
                            && index >= 0 && index < _RespSettings.DatabaseCount)
                        {
                            database = (int)index;
                            containerName = null;
                        }
                    }
                    else if (spec.Name == "pepperx.select")
                    {
                        string selected = Encoding.UTF8.GetString(q[1]);
                        if (Container.IsValidName(selected)) containerName = selected;
                    }
                    slotEntry.Add(-1);
                    slotReply.Add(null);
                    slotSpec.Add(spec);
                    continue;
                }

                try
                {
                    DataTypeCommand command = Parse(spec, q);
                    DataTypeContext context = await ContextAsync(state, database, containerName, token).ConfigureAwait(false);
                    context.CanBlock = false;
                    if (command is ScriptCommand)
                    {
                        hasScripts = true;
                        UseScriptDatabases(context);
                    }
                    slotEntry.Add(entries.Count);
                    slotReply.Add(null);
                    slotSpec.Add(spec);
                    entries.Add(new DataTypeTransactionEntry(context, command));
                }
                catch (CommandException ex)
                {
                    slotEntry.Add(-1);
                    slotReply.Add(CommandReply.Error(ex.Message));
                    slotSpec.Add(spec);
                }
            }

            DataTypeContext own = await ContextAsync(state, token).ConfigureAwait(false);
            DataTypeTransactionResult result;
            if (entries.Count > 0)
            {
                try
                {
                    result = hasScripts
                        ? await ExecScriptsAsync(state, own, queued, slotSpec, slotEntry, entries, token).ConfigureAwait(false)
                        : await _Transactions.ExecuteAsync(state.Transaction, own, entries, token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is ScriptBusyException || e is ScriptLimitException)
                {
                    state.Transaction.EndMulti();
                    state.Transaction.Unwatch();
                    DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeExecAborted);
                    string reason = e.Message.StartsWith("ERR ", StringComparison.Ordinal) ? e.Message.Substring(4) : e.Message;
                    return CommandReply.Error("EXECABORT Transaction discarded because of: " + reason);
                }
            }
            else
            {
                bool hold = await _Transactions.WatchesHoldAsync(state.Transaction, own, token).ConfigureAwait(false);
                state.Transaction.EndMulti();
                state.Transaction.Unwatch();
                result = new DataTypeTransactionResult { Executed = hold };
                DataTypeTelemetry.RecordTransaction(hold ? DataTypeTelemetry.OutcomeExecuted : DataTypeTelemetry.OutcomeWatchAborted);
            }
            if (!result.Executed) return CommandReply.NilArray;

            List<CommandReply> replies = new List<CommandReply>(queued.Count);
            List<List<CommandReply>?> frames = new List<List<CommandReply>?>(queued.Count);
            bool anyFrames = false;
            for (int i = 0; i < queued.Count; i++)
            {
                if (slotEntry[i] >= 0)
                {
                    CommandReply r = result.Replies[slotEntry[i]];
                    _Statistics.RecordCall(slotSpec[i]!.Name, 0, r.IsError);
                    replies.Add(r);
                    frames.Add(null);
                    continue;
                }
                if (slotReply[i] != null)
                {
                    replies.Add(slotReply[i]!);
                    frames.Add(null);
                    continue;
                }

                state.ExecFrames = new List<CommandReply>();
                CommandReply reply;
                try
                {
                    reply = await RunAsync(slotSpec[i]!, queued[i], state, true, token).ConfigureAwait(false);
                }
                catch (Exception e) when (!(e is OperationCanceledException))
                {
                    // The other commands have run already, so the error belongs to this one only.
                    reply = CommandReply.Error("ERR " + PepperX.Core.Helpers.ClientErrorText.Of(e));
                }
                finally
                {
                    List<CommandReply> emitted = state.ExecFrames;
                    state.ExecFrames = null;
                    frames.Add(emitted.Count > 0 ? emitted : null);
                    if (emitted.Count > 0) anyFrames = true;
                }
                replies.Add(reply);
            }

            if (!anyFrames) return CommandReply.Arr(replies);

            // Subscribe commands inside EXEC write their frames in place of a reply, as Redis does.
            System.Buffers.ArrayBufferWriter<byte> buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
            byte[] header = Encoding.ASCII.GetBytes("*" + replies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n");
            System.Buffers.BuffersExtensions.Write(buffer, header);
            for (int i = 0; i < replies.Count; i++)
            {
                if (frames[i] != null)
                {
                    foreach (CommandReply f in frames[i]!) RespReplyWriter.Write(buffer, f, state.Resp3);
                }
                else if (!ReferenceEquals(replies[i], NoReply))
                {
                    RespReplyWriter.Write(buffer, replies[i], state.Resp3);
                }
            }
            state.RawReply = buffer.WrittenSpan.ToArray();
            return NoReply;
        }

        private async Task<DataTypeTransactionResult> ExecScriptsAsync(RespConnectionState state, DataTypeContext own, List<IReadOnlyList<byte[]>> queued, List<RespCommandSpec?> specs, List<int> slotEntry, List<DataTypeTransactionEntry> entries, CancellationToken token)
        {
            ScriptAccess access = ScriptAccessFor(state);
            MakeRoomForScript();
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, state.Closing.Token))
            {
                // The connection's reader goes on, so that it notices when the client leaves.
                await Task.Yield();

                // One slot and every compiled script first, so that the transaction waits for neither while it holds locks.
                using (ScriptSlot slot = await access.Service.EnterAsync(access, linked.Token).ConfigureAwait(false))
                using (ScriptBatch batch = new ScriptBatch(access.Service.Admission))
                {
                    for (int i = 0; i < queued.Count; i++)
                    {
                        ScriptCommand? script = slotEntry[i] >= 0 ? entries[slotEntry[i]].Command as ScriptCommand : null;
                        try
                        {
                            if (script != null)
                            {
                                script.Batch = batch;
                                script.Prepared = await access.Service.ResolveAsync(access, script, batch, linked.Token).ConfigureAwait(false);
                                batch.Count(script.Prepared.Code);
                            }
                            else if (specs[i]?.Name == "script|load")
                            {
                                ScriptDefinition loaded = access.Service.Compile(queued[i][2], linked.Token);
                                batch.Count(loaded.Code);
                                batch.Add(loaded);
                            }
                            else if (specs[i]?.Name == "script|flush") batch.Flush();
                            else await _FunctionCommands.PrepareAsync(access, specs[i]?.Name, queued[i], batch, state.ScriptReplies ??= new ScriptReplyMemory(), linked.Token).ConfigureAwait(false);
                        }
                        catch (CommandException e) when (!(e is ScriptBusyException))
                        {
                            // The command answers it in its place. SCRIPT LOAD compiles again when its turn comes.
                            if (script != null) script.PreparationError = e;
                        }
                    }

                    // When the client leaves, only the running script ends: without undo, the batch must not stop halfway.
                    state.ScriptReplies ??= new ScriptReplyMemory();
                    foreach (DataTypeTransactionEntry entry in entries)
                    {
                        entry.Context.Closing = state.Closing.Token;
                        entry.Context.ScriptReplies = state.ScriptReplies;
                    }
                    state.Transaction.Slot = slot;
                    return await _Transactions.ExecuteAsync(state.Transaction, own, entries, token).ConfigureAwait(false);
                }
            }
        }

        private void ResetConnection(RespConnectionState state)
        {
            _PubSub.UnsubscribeAll(state);
            state.Transaction.Reset();
            state.Queued.Clear();
        }

        private void AttachOutbound(RespConnectionState state)
        {
            Guid guid = state.ClientGuid;
            RespOutbound outbound = new RespOutbound(
                () =>
                {
                    try
                    {
                        return _Listener?.RetrieveClientByGuid(guid)?.TcpClient;
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                },
                () =>
                {
                    // Release the subscriptions first: the listener may not notice the disconnect while a write is stuck.
                    CloseConnection(state);
                    try { _Listener?.DisconnectClientByGuid(guid); } catch (Exception) { }
                },
                "client " + state.Id + " (" + state.RemoteAddress + ")",
                (string message) => _Logging?.Debug("[RespProtocolHandler] client " + state.Id + ": " + message));
            outbound.LimitBytes = _RespSettings.PubSubOutputBufferBytes;
            state.Outbound = outbound;
        }

        private void CloseConnection(RespConnectionState state)
        {
            try { state.Closing.Cancel(); } catch (ObjectDisposedException) { }
            _PubSub.UnsubscribeAll(state);
            state.LeaveSnapshot();
            state.Outbound?.Close();
            state.ScriptReplies?.Release();
        }

        private void ReleaseConnection(RespConnectionState state)
        {
            // Its last command has run, and that may have been a SUBSCRIBE or a WATCH.
            ResetConnection(state);
            state.ScriptReplies?.Release();
        }

        #endregion

        #region Private-Methods

        private CommandReply Reject(string? name, string message)
        {
            if (name != null) _Statistics.RecordRejected(name);
            _Statistics.RecordError(message);
            return CommandReply.Error(message);
        }

        private static AnalyticsProtocolEnum ProtocolOf(CommandSourceEnum source)
        {
            switch (source)
            {
                case CommandSourceEnum.Rest: return AnalyticsProtocolEnum.Rest;
                case CommandSourceEnum.WebSocket: return AnalyticsProtocolEnum.Websocket;
                // MCP's command source does not say which of its two listeners the request came to.
                case CommandSourceEnum.Mcp: return AnalyticsProtocolEnum.McpHttp;
                default: return AnalyticsProtocolEnum.Resp;
            }
        }

        // A transaction waits for a limited time in all, from its first command to the end of EXEC.
        private async ValueTask<bool> HasMemoryForAsync(TransactionState? transaction, CancellationToken token)
        {
            if (HasMemoryFor()) return true;
            if (_Store!.EvictionPolicy == EvictionPolicyEnum.NoEviction) return false;

            // Redis never meets a key in use. Here a script can hold those that could be evicted, so wait for it, without locks.
            MemoryRoomWait room = transaction?.Room ?? new MemoryRoomWait(_Store.Evictor);
            if (transaction != null) transaction.Room = room;
            while (true)
            {
                MemoryRoomEnum settled = room.TrySettle(null);
                if (settled != MemoryRoomEnum.Busy) return settled == MemoryRoomEnum.Available;
                await room.WaitAsync(token).ConfigureAwait(false);
            }
        }

        private bool HasMemoryFor()
        {
            // Redis refuses denyoom commands while used memory is over maxmemory and eviction cannot bring it under.
            MemoryStore store = _Store!;
            if (store.Accountant.UsedBytes <= store.MaxMemoryBytes) return true;
            if (store.EvictionPolicy == EvictionPolicyEnum.NoEviction) return false;
            for (int attempt = 0; attempt < store.ReserveEvictionAttempts; attempt++)
            {
                // Other writers can refill the room a pass made; repeat while passes still evict.
                int evicted = store.Evictor.EvictToLimit();
                if (store.Accountant.UsedBytes <= store.MaxMemoryBytes) return true;
                if (evicted == 0) Thread.Yield();
            }
            return store.Accountant.UsedBytes <= store.MaxMemoryBytes;
        }

        private static string ArityError(string name)
        {
            // Module commands (vector sets) name themselves in upper case in arity errors, as the parser does.
            DataTypeCommandSpec? dataType;
            if (DataTypeCommandParser.TryGetSpec(name, out dataType) && dataType != null && dataType.Family == DataTypeFamilyEnum.VectorSet)
            {
                return PepperX.Core.DataTypes.Vectors.VectorSetErrors.WrongArity(name);
            }
            // Query Engine commands and subcommands (FT.SEARCH, FT.CURSOR|READ) too.
            if (name.StartsWith("FT.", StringComparison.OrdinalIgnoreCase)) return PepperX.Core.DataTypes.Vectors.VectorSetErrors.WrongArity(name);
            return RedisErrors.WrongArgumentCount(name);
        }

        private static IReadOnlyList<ReadOnlyMemory<byte>> ToMemory(IReadOnlyList<byte[]> args)
        {
            // One small view instead of a list and its backing array per command (M21: hot path).
            return new ByteArrayMemoryList(args);
        }

        private void Drain(Guid clientGuid)
        {
            if (_Queues.TryGetValue(clientGuid, out RespCommandQueue? queue)) Drain(clientGuid, queue);
        }

        private void Drain(Guid clientGuid, RespCommandQueue queue)
        {
            if (queue.IsEmpty || !queue.TryEnter()) return;
            // Runs on the read loop's thread until a command waits; the read loop then goes back to reading.
            Task drain = DrainAsync(clientGuid, queue);
            if (!drain.IsCompleted) _ = drain.ContinueWith(t => _Logging?.Warn("[RespProtocolHandler] drain failed: " + t.Exception?.GetBaseException().Message), TaskContinuationOptions.OnlyOnFaulted);
        }

        private void OnClientConnected(object? sender, ClientConnectedEventArgs e)
        {
            ClientInfo? client = _Listener?.RetrieveClientByGuid(e.GUID);
            RespConnectionState state = new RespConnectionState();
            state.Id = Interlocked.Increment(ref _NextClientId);
            state.RemoteAddress = e.RemoteEndPoint?.ToString() ?? String.Empty;
            // Behind a load balancer that sends a PROXY header, laddr is the address the client connected to.
            state.LocalAddress = client?.LocalEndPoint?.ToString() ?? String.Empty;
            state.ClientGuid = e.GUID;
            AttachOutbound(state);
            _States[e.GUID] = state;
            _Statistics.RecordConnection();
            _Queues[e.GUID] = new RespCommandQueue(state);
            PepperXTelemetry.RespConnectionOpened();
            _Analytics?.Recorder.ConnectionOpened(AnalyticsProtocolEnum.Resp);
        }

        private void OnClientDisconnected(object? sender, ClientDisconnectedEventArgs e)
        {
            // The queue first: closing the connection wakes a blocked command, and then its drainer has to know. Commands that
            // were received and do not wait still run, on this connection's state, and the last drainer releases it.
            if (_Queues.TryRemove(e.GUID, out RespCommandQueue? queue)) queue.Complete();
            if (_States.TryRemove(e.GUID, out RespConnectionState? closed)) CloseConnection(closed);
            if (queue != null && queue.TryFinish()) ReleaseConnection(queue.State);

            // The listener raises this after the connection's last requests, but should a command be added after the queue
            // left the list, no read would start its drainer: either this or Enqueue starts it.
            if (queue != null) Drain(e.GUID, queue);
            PepperXTelemetry.RespConnectionClosed();
            _Analytics?.Recorder.ConnectionClosed(AnalyticsProtocolEnum.Resp);
        }

        private void OnRequestReceived(object? sender, RespRequestEventArgs e)
        {
            // The request is a view over the listener's receive buffer, valid until RequestsParsed. Commands are
            // queued and may run after that (a blocking pop, a Durable-mode database call), so each argument is
            // copied into its own array; a bulk string the listener received into its own array (16 KiB and more)
            // is taken without a copy, so SET stores the received array itself.
            RespRequest request = e.Request;
            int count = request.Count;
            if (count == 0) return;
            List<byte[]> args = new List<byte[]>(count);
            for (int i = 0; i < count; i++)
            {
                args.Add(request.TakeArgument(i));
            }
            Enqueue(e.ClientGUID, args, request.Size);
        }

        private void OnRequestsParsed(object? sender, RespRequestsParsedEventArgs e)
        {
            Drain(e.ClientGUID);
        }

        private void OnProtocolError(object? sender, RespProtocolErrorEventArgs e)
        {
            // POST and Host: close the connection with no reply, as Redis does; the listener does that itself.
            if (e.Kind == RespProtocolErrorEnum.SecurityWarning) return;

            // Queued behind the connection's earlier commands, so their replies leave first; the drain writes the
            // error and closes the connection.
            e.Handled = true;
            if (!_Queues.TryGetValue(e.ClientGUID, out RespCommandQueue? queue)) return;
            queue.State.ProtocolError = e.Message;
            queue.Add(ProtocolErrorMarker);
            Drain(e.ClientGUID);
        }

        private void Enqueue(Guid clientGuid, List<byte[]> args, long size)
        {
            if (args.Count == 0) return;
            _Statistics.RecordBytes(size, 0);
            if (!_Queues.TryGetValue(clientGuid, out RespCommandQueue? queue)) return;
            RespConnectionState state = queue.State;
            state.BytesIn += size;
            if (_Analytics != null && _Analytics.Recorder.Enabled) (state.Analytics ??= new RespAnalyticsState()).Arrived(args, Stopwatch.GetTimestamp(), size);

            // Commands are queued and run by one drainer per connection (RespCommandQueue), started by the read
            // loop once the read's requests are parsed: replies leave in the order the commands arrived, as the
            // protocol requires, and a command that waits never stops the connection from being read.
            queue.Add(args);
            if (queue.Completed) Drain(clientGuid, queue);
        }

        private async Task DrainAsync(Guid clientGuid, RespCommandQueue queue)
        {
            CancellationToken token = _Cts?.Token ?? CancellationToken.None;
            // Replies are rendered into one buffer per connection and written once per burst: when the pump has
            // drained every queued command (the end of a client's pipeline), before any command that does not
            // complete synchronously (so no reply waits behind a slow or blocking command), and before commands
            // that write to the connection themselves (subscribe confirmations, queued pub/sub output).
            ArrayBufferWriter<byte> output = queue.Output;
            RespConnectionState state = queue.State;
            while (true)
            {
                while (queue.TryTake(out List<byte[]> args))
                {
                    if (output.WrittenCount == 0 && output.Capacity > MaxBufferedOutputBytes)
                    {
                        // Release a buffer a large reply grew, rather than hold it for the life of the connection.
                        output = new ArrayBufferWriter<byte>(4096);
                        queue.Output = output;
                    }

                    if (ReferenceEquals(args, ProtocolErrorMarker))
                    {
                        // A malformed request: answer after every earlier reply, then close, as Redis does.
                        RespReplyWriter.Write(output, CommandReply.Error("ERR " + (state.ProtocolError ?? "Protocol error")), state.Resp3);
                        Flush(state, output);
                        if (state.Outbound != null) await state.Outbound.DrainAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        EndDrain(clientGuid, queue);
                        return;
                    }

                    string command = RespCommandNames.Upper(args[0]);
                    long startTs = Stopwatch.GetTimestamp();
                    Activity? activity = null;
                    if (PepperXTelemetry.ActivitySource.HasListeners())
                    {
                        activity = PepperXTelemetry.StartActivity("resp " + command, ActivityKind.Server);
                        activity?.SetTag("pepperx.protocol", "resp");
                        activity?.SetTag("pepperx.operation", command);
                    }

                    // A script must not run, or hold its reply, while earlier replies wait for the client.
                    if (output.WrittenCount > 0 && (WritesOutOfBand(command, state) || RunsScripts(command, state))) Flush(state, output);

                    // Analytics (M25.2): start is the command's arrival; the spec is set by ExecuteAsync.
                    RespAnalyticsState? analytics = _Analytics != null && _Analytics.Recorder.Enabled ? (state.Analytics ??= new RespAnalyticsState()) : null;
                    long analyticsStart = 0;
                    long analyticsBytesIn = 0;
                    int analyticsWritten = output.WrittenCount;
                    bool unexpected = false;
                    if (analytics != null)
                    {
                        analyticsStart = analytics.TakeArrival(args, startTs, out analyticsBytesIn);
                        analytics.Spec = null;
                    }

                    CommandReply reply;
                    int directBytes = 0;
                    bool ok = true;
                    try
                    {
                        ValueTask<CommandReply> execution = ExecuteAsync(args, state, token);
                        if (!execution.IsCompleted && output.WrittenCount > 0)
                        {
                            Flush(state, output);
                            analyticsWritten = 0;
                        }
                        reply = await execution.ConfigureAwait(false);
                        ok = !reply.IsError;
                    }
                    catch (PepperXException ex)
                    {
                        ok = false;
                        PepperXTelemetry.RecordException(activity, ex);
                        reply = CommandReply.Error("ERR " + ex.Message);
                        _Statistics.RecordError(reply.AsString() ?? String.Empty);
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        unexpected = true;
                        PepperXTelemetry.RecordException(activity, ex);
                        reply = CommandReply.Error("ERR " + PepperX.Core.Helpers.ClientErrorText.Of(ex));
                        _Statistics.RecordError(reply.AsString() ?? String.Empty);
                    }
                    finally
                    {
                        activity?.Dispose();
                        PepperXTelemetry.RecordResp(command, Stopwatch.GetElapsedTime(startTs).TotalSeconds, ok);
                    }

                    // Sending can take as long as the client likes, and other scripts need the memory now.
                    bool isUnread = false;
                    if (state.ScriptReplies != null)
                    {
                        if (state.Outbound == null) AttachOutbound(state);
                        isUnread = state.ScriptReplies.BeginSend(state.Outbound!, reply.Items == null && reply.Entries == null ? reply.Bytes?.Length ?? 0 : null);
                    }

                    if (ReferenceEquals(reply, NoReply))
                    {
                        byte[]? raw = state.RawReply;
                        state.RawReply = null;
                        if (raw != null && raw.Length > 0) output.Write(raw);
                    }
                    else if (reply.Kind == CommandReplyKindEnum.BulkString && reply.Bytes != null && reply.Bytes.Length >= LargeReplyBytes
                        && state.Outbound != null && !state.Outbound.IsQueued)
                    {
                        // A large value (GET of a big string) goes from the stored bytes straight to the socket, after
                        // the replies buffered ahead of it, instead of being copied into the reply buffer.
                        RespReplyWriter.BulkHeader(output, reply.Bytes.Length);
                        directBytes = output.WrittenCount - analyticsWritten + reply.Bytes.Length;
                        Flush(state, output);
                        analyticsWritten = 0;
                        // The span overload: should the connection start queueing meanwhile it copies, rather than
                        // queue a reference to bytes an in-place write (SETRANGE, APPEND) could change before the send.
                        state.Outbound.Write(new ReadOnlySpan<byte>(reply.Bytes));
                        state.BytesOut += reply.Bytes.Length;
                        _Statistics.RecordBytes(0, reply.Bytes.Length);
                        output.Write(Crlf);
                    }
                    else if (!TryRender(state, output, reply, ref directBytes, ref analyticsWritten))
                    {
                        // The client is gone, or the reply cannot be finished. The client may have a part of it, so nothing can follow.
                        output.ResetWrittenCount();
                        EndDrain(clientGuid, queue);
                        return;
                    }

                    if (state.LeftWhileBlocked)
                    {
                        EndDrain(clientGuid, queue);
                        return;
                    }

                    if (analytics != null) AnalyticsReplied(state, analytics, args, reply, unexpected, analyticsStart, analyticsBytesIn, directBytes + output.WrittenCount - analyticsWritten);

                    if (isUnread)
                    {
                        // What is left of it can wait for the client as well.
                        Flush(state, output);
                        await state.Outbound!.EndTrackingAsync().ConfigureAwait(false);
                        state.ScriptReplies!.Release();
                    }

                    // QUIT releases subscriptions before its reply, so a later PUBSUB NUMSUB from another connection
                    // no longer counts this one (Redis frees the client right after writing the reply).
                    if (state.CloseRequested) _PubSub.UnsubscribeAll(state);
                    if (state.CloseRequested || output.WrittenCount >= MaxBufferedOutputBytes) Flush(state, output);

                    if (state.CloseRequested)
                    {
                        if (state.Outbound != null) await state.Outbound.DrainAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        EndDrain(clientGuid, queue);
                        return;
                    }
                }

                if (output.WrittenCount > 0 || (state.Analytics != null && state.Analytics.Count > 0)) Flush(state, output);

                // Release, then look again: a request queued after the last TryTake but before the release would
                // otherwise wait for the next read.
                queue.Exit();
                if (queue.TryFinish()) ReleaseConnection(state);
                if (queue.IsEmpty || !queue.TryEnter()) return;
            }
        }

        // Sends a long reply while it is rendered: its encoded form can be many times the limit of an array.
        private bool TryRender(RespConnectionState state, ArrayBufferWriter<byte> output, CommandReply reply, ref int sent, ref int analyticsWritten)
        {
            if (reply.Items == null && reply.Entries == null)
            {
                RespReplyWriter.Write(output, reply, state.Resp3);
                return true;
            }
            long before = state.BytesOut;
            int written = output.WrittenCount;
            try
            {
                RespReplyWriter.Write(new RespReplyBuffer(output, MaxStreamedOutputBytes, full => SendPart(state, full)), reply, state.Resp3);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                _Logging?.Warn("[RespProtocolHandler] a reply could not be sent: " + ex.GetBaseException().Message);
                return false;
            }
            if (state.BytesOut != before)
            {
                sent = (int)Math.Min(Int32.MaxValue / 2, state.BytesOut - before - written);
                analyticsWritten = 0;
            }
            return true;
        }

        private void SendPart(RespConnectionState state, ArrayBufferWriter<byte> output)
        {
            if (state.Closing.IsCancellationRequested) throw new OperationCanceledException();
            if (state.Outbound == null || !state.Outbound.IsQueued)
            {
                Flush(state, output);
                return;
            }
            // Pushed messages can come between two parts, so a subscriber's reply has to stay whole. Beyond the limit of its queue
            // the connection is closed, and the rest of the reply is of no use.
            if (output.WrittenCount <= state.Outbound.LimitBytes) return;
            Flush(state, output);
            throw new OperationCanceledException();
        }

        private static bool RunsScripts(string command, RespConnectionState state)
        {
            if (!state.Transaction.InMulti) return IsScript(command);
            if (command != "EXEC") return false;
            foreach (IReadOnlyList<byte[]> queued in state.Queued)
            {
                if (IsScript(RespCommandNames.Upper(queued[0]))) return true;
            }
            return false;
        }

        private static bool IsScript(string command)
        {
            return command.StartsWith("EVAL", StringComparison.Ordinal) || command.StartsWith("FCALL", StringComparison.Ordinal) || command == "FUNCTION";
        }

        private void EndDrain(Guid clientGuid, RespCommandQueue queue)
        {
            queue.Stop();
            try { _Listener?.DisconnectClientByGuid(clientGuid); } catch (Exception) { }
            queue.Exit();
            if (queue.TryFinish()) ReleaseConnection(queue.State);
        }

        private void Flush(RespConnectionState state, ArrayBufferWriter<byte> output)
        {
            int count = output.WrittenCount;
            if (count == 0)
            {
                if (state.Analytics != null && state.Analytics.Count > 0) AnalyticsFlushed(state);
                return;
            }
            state.BytesOut += count;
            _Statistics.RecordBytes(0, count);
            if (state.Outbound == null) AttachOutbound(state);
            state.Outbound!.Write(output.WrittenSpan);
            if (state.Analytics != null && state.Analytics.Count > 0) AnalyticsFlushed(state);
            // Only the count is reset: Clear() would zero the whole buffer. A buffer grown past the limit by a large
            // reply is replaced by the drainer once it is empty (DrainAsync), so it is not held for the connection's life.
            output.ResetWrittenCount();
        }

        private void AnalyticsReplied(RespConnectionState state, RespAnalyticsState analytics, List<byte[]> args, CommandReply reply, bool unexpected, long start, long bytesIn, int bytesOut)
        {
            // First byte: the reply is in the connection's output buffer. The command is held until the buffer is
            // flushed, so every command of a pipeline gets the flush's end time.
            long first = Stopwatch.GetTimestamp();
            AnalyticsHost host = _Analytics!;
            AnalyticsRecorder recorder = host.Recorder;
            RespCommandSpec? spec = analytics.Spec;
            AnalyticsSeriesHandle series = spec != null ? host.Registry.Resp(spec.AnalyticsOperationId) : host.Registry.RespUnknown;
            AnalyticsStatusClassEnum cls = AnalyticsStatusClassEnum.Success;
            if (reply.IsError)
            {
                string kind = RespAnalyticsState.ErrorKind(reply.AsString());
                cls = AnalyticsStatusClassMapper.FromRespReply(true, kind, unexpected);
                recorder.RecordDimension(AnalyticsDimensionKindEnum.RespErrorKind, AnalyticsProtocolEnum.Resp, kind);
            }
            if (bytesIn == 0)
            {
                for (int i = 0; i < args.Count; i++) bytesIn += args[i].Length;
            }
            if (recorder.CaptureClients) recorder.RecordDimension(analytics.ClientCell(recorder, state.LibraryName));

            byte[]? key = null;
            if (spec != null && spec.KeySpecs.Count > 0 && args.Count > 1 && recorder.CaptureKeys)
            {
                key = FirstKey(spec, args);
                DataTypeContainer? container = state.ResolvedContainer;
                if (key != null && container != null && recorder.ShouldSampleKey()) recorder.RecordKey(container.Id, key);
            }
            analytics.Add(series, cls, start, first, bytesIn, Math.Max(0, bytesOut), key);
        }

        private static byte[]? FirstKey(RespCommandSpec spec, IReadOnlyList<byte[]> args)
        {
            // Never the script's text, which can hold data of any kind.
            if (spec.DataTypeSpec == null || spec.DataTypeSpec.Family != DataTypeFamilyEnum.Script) return args[1];
            if (args.Count < 4 || !Int64.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long keys) || keys == 0) return null;
            return args[3];
        }

        private void AnalyticsFlushed(RespConnectionState state)
        {
            AnalyticsHost? host = _Analytics;
            RespAnalyticsState? analytics = state.Analytics;
            if (host == null || analytics == null) return;
            DataTypeContainer? container = state.ResolvedContainer;
            AnalyticsContainerHandle? handle = analytics.ContainerHandle(host.Recorder, container);
            analytics.Complete(host.Recorder, handle, container?.Id, Stopwatch.GetTimestamp(), _NodeId, state.RemoteAddress);
        }

        private static bool WritesOutOfBand(string command, RespConnectionState state)
        {
            // A connection with queued output (pub/sub) interleaves pushes with replies, and subscribe commands
            // write their confirmations directly; either way earlier replies must leave first.
            if (state.Subscriber != null || (state.Outbound != null && state.Outbound.IsQueued)) return true;
            switch (command)
            {
                case "SUBSCRIBE":
                case "PSUBSCRIBE":
                case "SSUBSCRIBE":
                case "UNSUBSCRIBE":
                case "PUNSUBSCRIBE":
                case "SUNSUBSCRIBE":
                case "QUIT":
                case "RESET":
                case "CLIENT":
                    return true;
                default:
                    return false;
            }
        }

        #endregion
    }
}