namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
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

        #endregion

        #region Private-Members

        private readonly ContainerService _Containers;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;
        private readonly RespSettings _RespSettings;
        private readonly IDataTypeEngine _Engine;
        private readonly MemoryStore? _Store;
        private readonly LoggingModule? _Logging;
        private readonly string _NodeId;
        private readonly RespCommandTable _Table;
        private readonly RespCommandStatistics _Statistics = new RespCommandStatistics();
        private readonly RespServerCommands _Server;
        private readonly RespContainerResolver _Resolver;
        private readonly DateTime _StartedUtc = DateTime.UtcNow;

        private readonly ConcurrentDictionary<Guid, RespConnectionState> _States = new ConcurrentDictionary<Guid, RespConnectionState>();
        private readonly ConcurrentDictionary<Guid, Channel<List<byte[]>>> _Queues = new ConcurrentDictionary<Guid, Channel<List<byte[]>>>();
        private readonly ConcurrentDictionary<string, bool> _KnownContainers = new ConcurrentDictionary<string, bool>();
        private long _NextClientId = 0;

        private RespListener? _Listener;
        private RespInterface? _Interface;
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
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public RespProtocolHandler(ContainerService containers, IMetadataDatabaseDriver db, PepperXSettings settings, IDataTypeEngine engine, MemoryStore? store, LoggingModule? logging, string nodeId = "")
        {
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _RespSettings = settings.Resp;
            _Engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _Store = store;
            _Logging = logging;
            _NodeId = nodeId ?? String.Empty;
            _Table = new RespCommandTable(RespServerCommands.Names, DataTypeCommandParser.Specs);
            _Server = new RespServerCommands(this);
            _Resolver = new RespContainerResolver(this);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the RESP listener.
        /// </summary>
        public void Start()
        {
            _Cts = new CancellationTokenSource();
            _Listener = new RespListener(_RespSettings.Port);
            _Interface = new RespInterface(_Listener);

            _Interface.ClientConnectedAction = args =>
            {
                RespConnectionState state = new RespConnectionState();
                state.Id = Interlocked.Increment(ref _NextClientId);
                state.RemoteAddress = args.RemoteEndPoint?.ToString() ?? String.Empty;
                try
                {
                    ClientInfo? info = _Listener?.RetrieveClientByGuid(args.GUID);
                    state.LocalAddress = info?.TcpClient?.Client?.LocalEndPoint?.ToString() ?? String.Empty;
                }
                catch (Exception)
                {
                }
                _States[args.GUID] = state;
                _Statistics.RecordConnection();
                StartQueue(args.GUID);
                PepperXTelemetry.RespConnectionOpened();
            };

            _Interface.ClientDisconnectedAction = args =>
            {
                _States.TryRemove(args.GUID, out _);
                if (_Queues.TryRemove(args.GUID, out Channel<List<byte[]>>? queue)) queue.Writer.TryComplete();
                PepperXTelemetry.RespConnectionClosed();
            };

            _Interface.ArrayHandler = e =>
            {
                Enqueue(e);
                return null!;
            };

            _ = _Listener.StartAsync(_Cts.Token);
        }

        /// <summary>
        /// Stop the RESP listener.
        /// </summary>
        public void Stop()
        {
            try { _Cts?.Cancel(); } catch (Exception) { }
            try { _Listener?.Stop(); } catch (Exception) { }
            _Interface?.Dispose();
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
        /// The container of the connection's selected database, created on first use and cached per connection.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Container.</returns>
        internal async Task<DataTypeContainer> CurrentContainerAsync(RespConnectionState state, CancellationToken token)
        {
            if (state.ResolvedForIndex == state.DatabaseIndex && state.ResolvedContainer != null) return state.ResolvedContainer;
            DataTypeContainer? container = await ResolveDatabaseAsync(state.DatabaseIndex, true, token).ConfigureAwait(false);
            if (container == null) throw new CommandException("ERR the container for database " + state.DatabaseIndex + " could not be created");
            state.ResolvedContainer = container;
            state.ResolvedForIndex = state.DatabaseIndex;
            return container;
        }

        /// <summary>
        /// The engine context for a command on a connection.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Context.</returns>
        internal async Task<DataTypeContext> ContextAsync(RespConnectionState state, CancellationToken token)
        {
            DataTypeContainer container = await CurrentContainerAsync(state, token).ConfigureAwait(false);
            DataTypeContext context = new DataTypeContext(container);
            context.Source = CommandSourceEnum.Resp;
            context.ReplyProtocol = state.Resp3 ? ReplyProtocolEnum.Resp3 : ReplyProtocolEnum.Resp2;
            context.NoTouch = state.NoTouch;
            context.ContainerResolver = _Resolver;
            return context;
        }

        /// <summary>
        /// Run one command on a connection and return its reply, counting it in the statistics. Errors become error
        /// replies with Redis's text.
        /// </summary>
        /// <param name="args">Command and arguments as raw bytes.</param>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        internal async Task<CommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            string name = Encoding.UTF8.GetString(args[0]);
            RespCommandSpec? spec = name.IndexOf('|') >= 0 ? null : _Table.Find(name);
            if (spec == null)
            {
                List<string> rest = new List<string>();
                for (int i = 1; i < args.Count; i++) rest.Add(Encoding.UTF8.GetString(args[i]));
                return Reject(null, RedisErrors.UnknownCommand(name, rest));
            }

            if (!spec.AcceptsArgumentCount(args.Count)) return Reject(spec.Name, ArityError(spec.Name));

            RespCommandSpec target = spec;
            if (spec.Subcommands.Count > 0 && args.Count >= 2)
            {
                string subName = Encoding.UTF8.GetString(args[1]);
                RespCommandSpec? sub = spec.FindSubcommand(subName);
                if (sub == null) return Reject(spec.Name, RedisErrors.UnknownSubcommand(subName, spec.Name));
                if (!sub.AcceptsArgumentCount(args.Count)) return Reject(sub.Name, ArityError(sub.Name));
                target = sub;
            }

            state.LastCommand = target.Name;
            state.LastCommandUtc = DateTime.UtcNow;
            state.CommandCount++;

            if (target.IsDenyOom && _Store != null && !HasMemoryFor())
            {
                _Store.Statistics.RecordOomRejection();
                return Reject(target.Name, RedisErrors.OutOfMemory);
            }

            long start = Stopwatch.GetTimestamp();
            CommandReply reply;
            try
            {
                if (target.IsServerCommand)
                {
                    reply = await _Server.ExecuteAsync(target, args, state, token).ConfigureAwait(false);
                }
                else
                {
                    DataTypeCommand command = DataTypeCommandParser.Parse(ToMemory(args));
                    DataTypeContext context = await ContextAsync(state, token).ConfigureAwait(false);
                    reply = await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);
                }
            }
            catch (CommandException ex)
            {
                reply = CommandReply.Error(ex.Message);
            }
            catch (InsufficientStorageException ex)
            {
                // Redis replies to a write refused at maxmemory with the OOM error class, not ERR.
                reply = CommandReply.Error(ex.Message.StartsWith("OOM ", StringComparison.Ordinal) ? ex.Message : RedisErrors.OutOfMemory);
            }

            long micros = (long)Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            bool failed = reply.IsError;
            _Statistics.RecordCall(target.Name, micros, failed);
            if (failed) _Statistics.RecordError(reply.AsString() ?? String.Empty);
            return reply;
        }

        #endregion

        #region Private-Methods

        private CommandReply Reject(string? name, string message)
        {
            if (name != null) _Statistics.RecordRejected(name);
            _Statistics.RecordError(message);
            return CommandReply.Error(message);
        }

        private bool HasMemoryFor()
        {
            // Redis refuses denyoom commands while used memory is over maxmemory and eviction cannot bring it under.
            MemoryStore store = _Store!;
            if (store.Accountant.UsedBytes <= store.MaxMemoryBytes) return true;
            if (store.EvictionPolicy != EvictionPolicyEnum.NoEviction) store.Evictor.EvictToLimit();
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

        private static List<ReadOnlyMemory<byte>> ToMemory(IReadOnlyList<byte[]> args)
        {
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>(args.Count);
            for (int i = 0; i < args.Count; i++) list.Add(args[i]);
            return list;
        }

        private Channel<List<byte[]>> StartQueue(Guid clientGuid)
        {
            return _Queues.GetOrAdd(clientGuid, guid =>
            {
                Channel<List<byte[]>> channel = Channel.CreateUnbounded<List<byte[]>>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false
                });

                _ = Task.Run(() => PumpAsync(guid, channel));
                return channel;
            });
        }

        private void Enqueue(RespDataReceivedEventArgs e)
        {
            List<byte[]> args = ExtractArgs(e.Value);
            if (args.Count == 0) return;
            long size = e.MessageBytes != null ? e.MessageBytes.Length : 0;
            _Statistics.RecordBytes(size, 0);
            RespConnectionState? state;
            if (_States.TryGetValue(e.ClientGUID, out state)) state.BytesIn += size;

            // Commands are queued and executed by one pump per connection: the listener's read loop is never
            // blocked by database or storage work, while replies still leave in the order the commands
            // arrived, as the protocol requires.
            StartQueue(e.ClientGUID).Writer.TryWrite(args);
        }

        private async Task PumpAsync(Guid clientGuid, Channel<List<byte[]>> channel)
        {
            CancellationToken token = _Cts?.Token ?? CancellationToken.None;
            while (await channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out List<byte[]>? args))
                {
                    RespConnectionState state = _States.GetOrAdd(clientGuid, _ => new RespConnectionState { Id = Interlocked.Increment(ref _NextClientId) });

                    string command = Encoding.UTF8.GetString(args[0]).ToUpperInvariant();
                    long startTs = Stopwatch.GetTimestamp();
                    Activity? activity = PepperXTelemetry.StartActivity("resp " + command, ActivityKind.Server);
                    activity?.SetTag("pepperx.protocol", "resp");
                    activity?.SetTag("pepperx.operation", command);

                    CommandReply reply;
                    bool ok = true;
                    try
                    {
                        reply = await ExecuteAsync(args, state, token).ConfigureAwait(false);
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
                        PepperXTelemetry.RecordException(activity, ex);
                        reply = CommandReply.Error("ERR " + ex.Message);
                        _Statistics.RecordError(reply.AsString() ?? String.Empty);
                    }
                    finally
                    {
                        activity?.Dispose();
                        PepperXTelemetry.RecordResp(command, Stopwatch.GetElapsedTime(startTs).TotalSeconds, ok);
                    }

                    byte[] bytes = RespReplyWriter.ToBytes(reply, state.Resp3);
                    state.BytesOut += bytes.Length;
                    _Statistics.RecordBytes(0, bytes.Length);
                    SendToClient(clientGuid, bytes);

                    if (state.CloseRequested)
                    {
                        try { _Listener?.DisconnectClientByGuid(clientGuid); } catch (Exception) { }
                        return;
                    }
                }
            }
        }

        private static List<byte[]> ExtractArgs(object? value)
        {
            // The listener decodes payloads as Latin-1, a lossless byte mapping, so each argument's original bytes
            // come back by encoding it again as Latin-1.
            List<byte[]> args = new List<byte[]>();
            if (value is object[] array)
            {
                foreach (object? element in array) args.Add(Encoding.Latin1.GetBytes(element?.ToString() ?? string.Empty));
            }
            else if (value is System.Collections.IEnumerable enumerable && value is not string)
            {
                foreach (object? element in enumerable) args.Add(Encoding.Latin1.GetBytes(element?.ToString() ?? string.Empty));
            }
            return args;
        }

        private void SendToClient(Guid clientGuid, byte[] response)
        {
            try
            {
                ClientInfo? info = _Listener?.RetrieveClientByGuid(clientGuid);
                TcpClient? client = info?.TcpClient;
                if (client == null || !client.Connected) return;

                // Small RESP replies interact badly with Nagle's algorithm plus delayed ACK, which stalls
                // request/response traffic by roughly 200ms per operation.
                if (!client.NoDelay) client.NoDelay = true;

                NetworkStream stream = client.GetStream();
                lock (client)
                {
                    stream.Write(response, 0, response.Length);
                    stream.Flush();
                }
            }
            catch (Exception ex)
            {
                _Logging?.Debug("[RespProtocolHandler] send failed: " + ex.Message);
            }
        }

        #endregion
    }
}
