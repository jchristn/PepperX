namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using RedisResp;
    using SyslogLogging;

    /// <summary>
    /// Hosts the Redis RESP protocol surface over the shared PepperX service layer. Each RESP database index
    /// maps to a container; values are stored as binary payloads. Commands on a single connection are
    /// processed in order; INCR-family commands are serialized per key on this node.
    /// </summary>
    public sealed class RespProtocolHandler
    {
        #region Private-Members

        private readonly ContainerService _Containers;
        private readonly ObjectWriteService _Writes;
        private readonly ObjectReadService _Reads;
        private readonly ObjectDeleteService _Deletes;
        private readonly ObjectExpiryService _Expiry;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly RespSettings _Settings;
        private readonly LoggingModule? _Logging;

        private readonly ConcurrentDictionary<Guid, RespConnectionState> _States = new ConcurrentDictionary<Guid, RespConnectionState>();
        private readonly IStringEngine? _Engine;
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _KeyLocks = new ConcurrentDictionary<string, SemaphoreSlim>();
        private readonly ConcurrentDictionary<Guid, Channel<List<string>>> _Queues = new ConcurrentDictionary<Guid, Channel<List<string>>>();
        private readonly ConcurrentDictionary<string, bool> _KnownContainers = new ConcurrentDictionary<string, bool>();

        private RespListener? _Listener;
        private RespInterface? _Interface;
        private CancellationTokenSource? _Cts;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the RESP protocol handler.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="writes">Write service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="expiry">Expiry service.</param>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="settings">RESP settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="engine">Durable-mode string engine, or null: when set, the INCR family and INCRBYFLOAT run through it under the key lock (M8-03).</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public RespProtocolHandler(ContainerService containers, ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes, ObjectExpiryService expiry, IMetadataDatabaseDriver db, RespSettings settings, LoggingModule? logging, IStringEngine? engine = null)
        {
            _Engine = engine;
            _Expiry = expiry ?? throw new ArgumentNullException(nameof(expiry));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the RESP listener.
        /// </summary>
        public void Start()
        {
            _Cts = new CancellationTokenSource();
            _Listener = new RespListener(_Settings.Port);
            _Interface = new RespInterface(_Listener);

            _Interface.ClientConnectedAction = args =>
            {
                _States[args.GUID] = new RespConnectionState();
                StartQueue(args.GUID);
                PepperXTelemetry.RespConnectionOpened();
            };

            _Interface.ClientDisconnectedAction = args =>
            {
                _States.TryRemove(args.GUID, out _);
                if (_Queues.TryRemove(args.GUID, out Channel<List<string>>? queue)) queue.Writer.TryComplete();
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

        #region Private-Methods-Dispatch

        private Channel<List<string>> StartQueue(Guid clientGuid)
        {
            return _Queues.GetOrAdd(clientGuid, guid =>
            {
                Channel<List<string>> channel = Channel.CreateUnbounded<List<string>>(new UnboundedChannelOptions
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
            List<string> args = ExtractArgs(e.Value);
            if (args.Count == 0) return;

            // Commands are queued and executed by one pump per connection: the listener's read loop is never
            // blocked by database or storage work, while replies still leave in the order the commands
            // arrived, as the protocol requires.
            StartQueue(e.ClientGUID).Writer.TryWrite(args);
        }

        private async Task PumpAsync(Guid clientGuid, Channel<List<string>> channel)
        {
            while (await channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out List<string>? args))
                {
                    RespConnectionState state = _States.GetOrAdd(clientGuid, _ => new RespConnectionState());

                    string command = args.Count > 0 ? args[0].ToUpperInvariant() : "(empty)";
                    long startTs = Stopwatch.GetTimestamp();
                    Activity? activity = PepperXTelemetry.StartActivity("resp " + command, ActivityKind.Server);
                    activity?.SetTag("pepperx.protocol", "resp");
                    activity?.SetTag("pepperx.operation", command);

                    byte[] response;
                    bool ok = true;
                    try
                    {
                        response = await DispatchAsync(args, state).ConfigureAwait(false);
                    }
                    catch (InsufficientStorageException ex)
                    {
                        // Redis replies to a write refused at maxmemory with the OOM error class, not ERR.
                        ok = false;
                        PepperXTelemetry.RecordException(activity, ex);
                        response = RespWire.Error(ex.Message.StartsWith("OOM ", StringComparison.Ordinal) ? ex.Message : "OOM command not allowed when used memory > 'maxmemory'.");
                    }
                    catch (PepperXException ex)
                    {
                        ok = false;
                        PepperXTelemetry.RecordException(activity, ex);
                        response = RespWire.Error("ERR " + ex.Message);
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        PepperXTelemetry.RecordException(activity, ex);
                        response = RespWire.Error("ERR " + ex.Message);
                    }
                    finally
                    {
                        activity?.Dispose();
                        PepperXTelemetry.RecordResp(command, Stopwatch.GetElapsedTime(startTs).TotalSeconds, ok);
                    }

                    SendToClient(clientGuid, response);
                }
            }
        }

        private async Task<byte[]> DispatchAsync(List<string> args, RespConnectionState state)
        {
            string cmd = args[0].ToUpperInvariant();
            CancellationToken ct = _Cts?.Token ?? CancellationToken.None;

            switch (cmd)
            {
                case "PING": return args.Count > 1 ? RespWire.BulkString(RespWire.ToBytes(args[1])) : RespWire.SimpleString("PONG");
                case "ECHO": return args.Count > 1 ? RespWire.BulkString(RespWire.ToBytes(args[1])) : RespWire.Error("ERR wrong number of arguments for 'echo'");
                case "HELLO": return Hello(args, state);
                case "AUTH": return RespWire.Error("ERR Client sent AUTH, but no password is set");
                case "SELECT": return Select(args, state);
                case "QUIT": return RespWire.SimpleString("OK");
                case "CLIENT": return Client(args, state);
                case "COMMAND": return Command(args);
                case "CONFIG": return Config(args);
                case "INFO": return Info(state);
                case "DBSIZE": return RespWire.Integer(await CountAsync(state, ct).ConfigureAwait(false));
                case "FLUSHDB": return await FlushDbAsync(state, ct).ConfigureAwait(false);
                case "GET": return await GetAsync(state, args, ct).ConfigureAwait(false);
                case "SET": return await SetAsync(state, args, ct).ConfigureAwait(false);
                case "SETNX": return await SetNxAsync(state, args, ct).ConfigureAwait(false);
                case "SETEX": return await SetExAsync(state, args, 1000, "setex", ct).ConfigureAwait(false);
                case "PSETEX": return await SetExAsync(state, args, 1, "psetex", ct).ConfigureAwait(false);
                case "GETEX": return await GetExAsync(state, args, ct).ConfigureAwait(false);
                case "GETSET": return await GetSetAsync(state, args, ct).ConfigureAwait(false);
                case "GETDEL": return await GetDelAsync(state, args, ct).ConfigureAwait(false);
                case "MGET": return await MGetAsync(state, args, ct).ConfigureAwait(false);
                case "MSET": return await MSetAsync(state, args, ct).ConfigureAwait(false);
                case "DEL":
                case "UNLINK": return await DelAsync(state, args, ct).ConfigureAwait(false);
                case "EXISTS": return await ExistsAsync(state, args, ct).ConfigureAwait(false);
                case "STRLEN": return await StrLenAsync(state, args, ct).ConfigureAwait(false);
                case "TYPE": return await TypeAsync(state, args, ct).ConfigureAwait(false);
                case "TTL": return await TtlAsync(state, args, false, ct).ConfigureAwait(false);
                case "PTTL": return await TtlAsync(state, args, true, ct).ConfigureAwait(false);
                case "EXPIRETIME": return await ExpireTimeAsync(state, args, false, ct).ConfigureAwait(false);
                case "PEXPIRETIME": return await ExpireTimeAsync(state, args, true, ct).ConfigureAwait(false);
                case "EXPIRE": return await ExpireAsync(state, args, 1000, false, "expire", ct).ConfigureAwait(false);
                case "PEXPIRE": return await ExpireAsync(state, args, 1, false, "pexpire", ct).ConfigureAwait(false);
                case "EXPIREAT": return await ExpireAsync(state, args, 1000, true, "expireat", ct).ConfigureAwait(false);
                case "PEXPIREAT": return await ExpireAsync(state, args, 1, true, "pexpireat", ct).ConfigureAwait(false);
                case "PERSIST": return await PersistAsync(state, args, ct).ConfigureAwait(false);
                case "KEYS": return await KeysAsync(state, args, ct).ConfigureAwait(false);
                case "SCAN": return await ScanAsync(state, args, ct).ConfigureAwait(false);
                case "INCR": return await IncrByAsync(state, args.Count > 1 ? args[1] : "", 1, ct).ConfigureAwait(false);
                case "INCRBY": return await IncrByAsync(state, args.Count > 1 ? args[1] : "", ParseLong(args, 2, 0), ct).ConfigureAwait(false);
                case "DECR": return await IncrByAsync(state, args.Count > 1 ? args[1] : "", -1, ct).ConfigureAwait(false);
                case "DECRBY": return await IncrByAsync(state, args.Count > 1 ? args[1] : "", -ParseLong(args, 2, 0), ct).ConfigureAwait(false);
                case "INCRBYFLOAT": return await IncrByFloatAsync(state, args, ct).ConfigureAwait(false);
                default: return RespWire.Error("ERR unknown command '" + args[0] + "'");
            }
        }

        #endregion

        #region Private-Methods-Connection-Commands

        private static byte[] Hello(List<string> args, RespConnectionState state)
        {
            if (args.Count > 1)
            {
                if (args[1] == "3") state.Resp3 = true;
                else if (args[1] == "2") state.Resp3 = false;
                else return RespWire.Error("NOPROTO unsupported protocol version");
            }

            List<byte[]> pairs = new List<byte[]>
            {
                RespWire.BulkString("server"), RespWire.BulkString("pepperx"),
                RespWire.BulkString("version"), RespWire.BulkString(Constants.ProductVersion),
                RespWire.BulkString("proto"), RespWire.Integer(state.Resp3 ? 3 : 2),
                RespWire.BulkString("id"), RespWire.Integer(1),
                RespWire.BulkString("mode"), RespWire.BulkString("standalone"),
                RespWire.BulkString("role"), RespWire.BulkString("master"),
                RespWire.BulkString("modules"), RespWire.Array(new List<byte[]>())
            };
            return RespWire.Map(pairs, state.Resp3);
        }

        private byte[] Select(List<string> args, RespConnectionState state)
        {
            if (args.Count < 2 || !int.TryParse(args[1], out int index)) return RespWire.Error("ERR invalid DB index");
            if (index < 0 || index >= _Settings.DatabaseCount) return RespWire.Error("ERR DB index is out of range");
            state.DatabaseIndex = index;
            return RespWire.SimpleString("OK");
        }

        private static byte[] Client(List<string> args, RespConnectionState state)
        {
            if (args.Count < 2) return RespWire.Error("ERR wrong number of arguments for 'client'");
            string sub = args[1].ToUpperInvariant();
            switch (sub)
            {
                case "SETNAME": state.Name = args.Count > 2 ? args[2] : string.Empty; return RespWire.SimpleString("OK");
                case "GETNAME": return RespWire.BulkString(state.Name);
                case "ID": return RespWire.Integer(1);
                default: return RespWire.SimpleString("OK");
            }
        }

        private static byte[] Command(List<string> args)
        {
            if (args.Count > 1 && args[1].ToUpperInvariant() == "COUNT") return RespWire.Integer(46);
            return RespWire.Array(new List<byte[]>());
        }

        private static byte[] Config(List<string> args)
        {
            if (args.Count > 1 && args[1].ToUpperInvariant() == "GET") return RespWire.Array(new List<byte[]>());
            return RespWire.SimpleString("OK");
        }

        private byte[] Info(RespConnectionState state)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("# Server\r\n");
            sb.Append("redis_version:7.0.0-pepperx-" + Constants.ProductVersion + "\r\n");
            sb.Append("redis_mode:standalone\r\n");
            sb.Append("# Keyspace\r\n");
            sb.Append("db" + state.DatabaseIndex + ":keys=0,expires=0,avg_ttl=0\r\n");
            return RespWire.BulkString(sb.ToString());
        }

        #endregion

        #region Private-Methods-Data-Commands

        private async Task<byte[]> GetAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 2) return RespWire.Error("ERR wrong number of arguments for 'get'");
            byte[]? value = await ReadValueAsync(state, args[1], ct).ConfigureAwait(false);
            return value == null ? RespWire.Null(state.Resp3) : RespWire.BulkString(value);
        }

        private async Task<byte[]> SetAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 3) return RespWire.Error("ERR wrong number of arguments for 'set' command");

            bool nx = false;
            bool xx = false;
            bool get = false;
            bool keepTtl = false;
            string? expireOption = null;
            long expireValue = 0;

            for (int i = 3; i < args.Count; i++)
            {
                string opt = args[i].ToUpperInvariant();
                if (opt == "NX" && !xx) nx = true;
                else if (opt == "XX" && !nx) xx = true;
                else if (opt == "GET") get = true;
                else if (opt == "KEEPTTL" && expireOption == null) keepTtl = true;
                else if ((opt == "EX" || opt == "PX" || opt == "EXAT" || opt == "PXAT") && expireOption == null && !keepTtl && i + 1 < args.Count)
                {
                    if (!TryParseInteger(args[i + 1], out expireValue)) return RespWire.Error("ERR value is not an integer or out of range");
                    expireOption = opt;
                    i++;
                }
                else return RespWire.Error("ERR syntax error");
            }

            ObjectExpiry expiry = keepTtl ? ObjectExpiry.Keep : ObjectExpiry.Default;
            bool alreadyExpired = false;
            if (expireOption != null)
            {
                if (expireValue <= 0) return RespWire.Error("ERR invalid expire time in 'set' command");
                DateTime? when = ResolveExpireTime(expireOption, expireValue);
                if (!when.HasValue) return RespWire.Error("ERR invalid expire time in 'set' command");
                if (when.Value <= DateTime.UtcNow) alreadyExpired = true;
                else expiry = ObjectExpiry.At(when.Value);
            }

            string container = await ContainerNameAsync(state, ct).ConfigureAwait(false);
            byte[]? old = get ? await ReadValueAsync(state, args[1], ct).ConfigureAwait(false) : null;

            if (alreadyExpired)
            {
                // Redis accepts an EXAT/PXAT in the past and the key is gone at once. Honour NX/XX against the
                // current key, then remove it rather than writing an object that is already expired.
                bool exists = get ? old != null : await _Reads.ExistsAsync(container, args[1], ct).ConfigureAwait(false);
                if ((nx && exists) || (xx && !exists)) return get ? NullOrBulk(state, old) : RespWire.Null(state.Resp3);
                await DeleteValueAsync(state, args[1], ct).ConfigureAwait(false);
                return get ? NullOrBulk(state, old) : RespWire.SimpleString("OK");
            }

            bool set = await WriteValueAsync(state, args[1], RespWire.ToBytes(args[2]), nx, xx, expiry, ct).ConfigureAwait(false);
            if (get) return NullOrBulk(state, old);
            if (!set) return RespWire.Null(state.Resp3);
            return RespWire.SimpleString("OK");
        }

        private async Task<byte[]> SetExAsync(RespConnectionState state, List<string> args, long unitMs, string name, CancellationToken ct)
        {
            if (args.Count != 4) return RespWire.Error("ERR wrong number of arguments for '" + name + "' command");
            if (!TryParseInteger(args[2], out long amount)) return RespWire.Error("ERR value is not an integer or out of range");
            if (amount <= 0) return RespWire.Error("ERR invalid expire time in '" + name + "' command");
            DateTime? when = ResolveExpireTime(unitMs == 1000 ? "EX" : "PX", amount);
            if (!when.HasValue) return RespWire.Error("ERR invalid expire time in '" + name + "' command");
            await WriteValueAsync(state, args[1], RespWire.ToBytes(args[3]), false, false, ObjectExpiry.At(when.Value), ct).ConfigureAwait(false);
            return RespWire.SimpleString("OK");
        }

        private async Task<byte[]> GetExAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 2) return RespWire.Error("ERR wrong number of arguments for 'getex' command");

            string? option = null;
            long amount = 0;
            for (int i = 2; i < args.Count; i++)
            {
                string opt = args[i].ToUpperInvariant();
                if (option != null) return RespWire.Error("ERR syntax error");
                if (opt == "PERSIST") option = opt;
                else if ((opt == "EX" || opt == "PX" || opt == "EXAT" || opt == "PXAT") && i + 1 < args.Count)
                {
                    if (!TryParseInteger(args[i + 1], out amount)) return RespWire.Error("ERR value is not an integer or out of range");
                    option = opt;
                    i++;
                }
                else return RespWire.Error("ERR syntax error");
            }

            DateTime? when = null;
            if (option != null && option != "PERSIST")
            {
                if (amount <= 0) return RespWire.Error("ERR invalid expire time in 'getex' command");
                when = ResolveExpireTime(option, amount);
                if (!when.HasValue) return RespWire.Error("ERR invalid expire time in 'getex' command");
            }

            byte[]? value = await ReadValueAsync(state, args[1], ct).ConfigureAwait(false);
            if (value == null) return RespWire.Null(state.Resp3);

            if (option == "PERSIST")
            {
                await SetExpiryAsync(state, args[1], null, ExpiryConditionEnum.IfHasExpiry, ct).ConfigureAwait(false);
            }
            else if (when.HasValue)
            {
                await SetExpiryAsync(state, args[1], when.Value, ExpiryConditionEnum.Always, ct).ConfigureAwait(false);
            }

            return RespWire.BulkString(value);
        }

        private async Task<byte[]> SetNxAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 3) return RespWire.Error("ERR wrong number of arguments for 'setnx'");
            bool set = await WriteValueAsync(state, args[1], RespWire.ToBytes(args[2]), true, false, ObjectExpiry.Default, ct).ConfigureAwait(false);
            return RespWire.Integer(set ? 1 : 0);
        }

        private async Task<byte[]> GetSetAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 3) return RespWire.Error("ERR wrong number of arguments for 'getset'");
            byte[]? old = await ReadValueAsync(state, args[1], ct).ConfigureAwait(false);
            await WriteValueAsync(state, args[1], RespWire.ToBytes(args[2]), false, false, ObjectExpiry.Default, ct).ConfigureAwait(false);
            return old == null ? RespWire.Null(state.Resp3) : RespWire.BulkString(old);
        }

        private async Task<byte[]> GetDelAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 2) return RespWire.Error("ERR wrong number of arguments for 'getdel'");
            byte[]? old = await ReadValueAsync(state, args[1], ct).ConfigureAwait(false);
            if (old == null) return RespWire.Null(state.Resp3);
            await DeleteValueAsync(state, args[1], ct).ConfigureAwait(false);
            return RespWire.BulkString(old);
        }

        private async Task<byte[]> MGetAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            List<byte[]> elements = new List<byte[]>();
            for (int i = 1; i < args.Count; i++)
            {
                byte[]? value = await ReadValueAsync(state, args[i], ct).ConfigureAwait(false);
                elements.Add(value == null ? RespWire.Null(state.Resp3) : RespWire.BulkString(value));
            }
            return RespWire.Array(elements);
        }

        private async Task<byte[]> MSetAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 3 || (args.Count - 1) % 2 != 0) return RespWire.Error("ERR wrong number of arguments for 'mset'");
            for (int i = 1; i + 1 < args.Count; i += 2)
            {
                await WriteValueAsync(state, args[i], RespWire.ToBytes(args[i + 1]), false, false, ObjectExpiry.Default, ct).ConfigureAwait(false);
            }
            return RespWire.SimpleString("OK");
        }

        private async Task<byte[]> DelAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            long deleted = 0;
            for (int i = 1; i < args.Count; i++)
            {
                if (await DeleteValueAsync(state, args[i], ct).ConfigureAwait(false)) deleted++;
            }
            return RespWire.Integer(deleted);
        }

        private async Task<byte[]> ExistsAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            long count = 0;
            string container = await ContainerNameAsync(state, ct).ConfigureAwait(false);
            for (int i = 1; i < args.Count; i++)
            {
                if (await _Reads.ExistsAsync(container, args[i], ct).ConfigureAwait(false)) count++;
            }
            return RespWire.Integer(count);
        }

        private async Task<byte[]> StrLenAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 2) return RespWire.Error("ERR wrong number of arguments for 'strlen'");
            ObjectMetadata? meta = await _Reads.ReadMetadataAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), args[1], ct).ConfigureAwait(false);
            return RespWire.Integer(meta?.SizeBytes ?? 0);
        }

        private async Task<byte[]> TypeAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 2) return RespWire.Error("ERR wrong number of arguments for 'type'");
            bool exists = await _Reads.ExistsAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), args[1], ct).ConfigureAwait(false);
            return RespWire.SimpleString(exists ? "string" : "none");
        }

        private async Task<byte[]> TtlAsync(RespConnectionState state, List<string> args, bool milliseconds, CancellationToken ct)
        {
            if (args.Count != 2) return RespWire.Error("ERR wrong number of arguments for '" + (milliseconds ? "pttl" : "ttl") + "' command");
            ObjectMetadata? meta = await ReadMetadataSafeAsync(state, args[1], ct).ConfigureAwait(false);
            if (meta == null) return RespWire.Integer(-2);
            if (!meta.ExpiresUtc.HasValue) return RespWire.Integer(-1);

            long remainingMs = (long)Math.Ceiling((meta.ExpiresUtc.Value - DateTime.UtcNow).TotalMilliseconds);
            if (remainingMs < 0) remainingMs = 0;
            // Redis rounds TTL to the nearest second: (ms + 500) / 1000.
            return RespWire.Integer(milliseconds ? remainingMs : (remainingMs + 500) / 1000);
        }

        private async Task<byte[]> ExpireTimeAsync(RespConnectionState state, List<string> args, bool milliseconds, CancellationToken ct)
        {
            if (args.Count != 2) return RespWire.Error("ERR wrong number of arguments for '" + (milliseconds ? "pexpiretime" : "expiretime") + "' command");
            ObjectMetadata? meta = await ReadMetadataSafeAsync(state, args[1], ct).ConfigureAwait(false);
            if (meta == null) return RespWire.Integer(-2);
            if (!meta.ExpiresUtc.HasValue) return RespWire.Integer(-1);
            long unixMs = new DateTimeOffset(ObjectExpiry.ToUtc(meta.ExpiresUtc.Value)).ToUnixTimeMilliseconds();
            return RespWire.Integer(milliseconds ? unixMs : unixMs / 1000);
        }

        private async Task<byte[]> ExpireAsync(RespConnectionState state, List<string> args, long unitMs, bool absolute, string name, CancellationToken ct)
        {
            if (args.Count < 3) return RespWire.Error("ERR wrong number of arguments for '" + name + "' command");
            if (!TryParseInteger(args[2], out long amount)) return RespWire.Error("ERR value is not an integer or out of range");

            bool nx = false, xx = false, gt = false, lt = false;
            for (int i = 3; i < args.Count; i++)
            {
                string opt = args[i].ToUpperInvariant();
                if (opt == "NX") nx = true;
                else if (opt == "XX") xx = true;
                else if (opt == "GT") gt = true;
                else if (opt == "LT") lt = true;
                else return RespWire.Error("ERR Unsupported option " + args[i]);
            }
            if (nx && (xx || gt || lt)) return RespWire.Error("ERR NX and XX, GT or LT options at the same time are not compatible");
            if (gt && lt) return RespWire.Error("ERR GT and LT options at the same time are not compatible");

            DateTime? when = ResolveExpireTime(absolute ? (unitMs == 1000 ? "EXAT" : "PXAT") : (unitMs == 1000 ? "EX" : "PX"), amount);
            if (!when.HasValue) return RespWire.Error("ERR invalid expire time in '" + name + "' command");

            ExpiryConditionEnum condition = ExpiryConditionEnum.Always;
            if (nx) condition = ExpiryConditionEnum.IfNoExpiry;
            else if (gt) condition = ExpiryConditionEnum.IfGreater;
            else if (lt) condition = ExpiryConditionEnum.IfLess;
            else if (xx) condition = ExpiryConditionEnum.IfHasExpiry;

            // XX combined with GT/LT also requires an existing expiry; GT already does, and LT with XX must not
            // apply to a key without one.
            if (xx && lt)
            {
                ObjectMetadata? meta = await ReadMetadataSafeAsync(state, args[1], ct).ConfigureAwait(false);
                if (meta == null || !meta.ExpiresUtc.HasValue) return RespWire.Integer(0);
            }

            // A time at or before now expires the key immediately (Redis deletes it and returns 1): the object
            // becomes invisible at once and the sweeper reclaims it.
            ExpiryUpdateResult result = await SetExpiryAsync(state, args[1], when.Value, condition, ct).ConfigureAwait(false);
            return RespWire.Integer(result.Applied ? 1 : 0);
        }

        private async Task<byte[]> PersistAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count != 2) return RespWire.Error("ERR wrong number of arguments for 'persist' command");
            ExpiryUpdateResult result = await SetExpiryAsync(state, args[1], null, ExpiryConditionEnum.IfHasExpiry, ct).ConfigureAwait(false);
            return RespWire.Integer(result.Applied ? 1 : 0);
        }

        private async Task<byte[]> KeysAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            string pattern = args.Count > 1 ? args[1] : "*";
            List<byte[]> matches = new List<byte[]>();
            foreach (string key in await ListKeysAsync(state, ct).ConfigureAwait(false))
            {
                if (GlobMatch(pattern, key)) matches.Add(RespWire.BulkString(key));
            }
            return RespWire.Array(matches);
        }

        private async Task<byte[]> ScanAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            int cursor = args.Count > 1 && int.TryParse(args[1], out int c) ? c : 0;
            string pattern = "*";
            int count = 100;
            for (int i = 2; i + 1 < args.Count; i += 2)
            {
                string opt = args[i].ToUpperInvariant();
                if (opt == "MATCH") pattern = args[i + 1];
                else if (opt == "COUNT" && int.TryParse(args[i + 1], out int n)) count = n;
            }

            List<string> all = await ListKeysAsync(state, ct).ConfigureAwait(false);
            List<byte[]> page = new List<byte[]>();
            int next = 0;
            for (int i = cursor; i < all.Count && page.Count < count; i++)
            {
                if (GlobMatch(pattern, all[i])) page.Add(RespWire.BulkString(all[i]));
                next = i + 1;
            }
            if (next >= all.Count) next = 0;

            List<byte[]> result = new List<byte[]> { RespWire.BulkString(next.ToString(CultureInfo.InvariantCulture)), RespWire.Array(page) };
            return RespWire.Array(result);
        }

        private async Task<byte[]> IncrByAsync(RespConnectionState state, string key, long delta, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(key)) return RespWire.Error("ERR wrong number of arguments");
            if (_Engine != null)
            {
                // Durable mode (M8-03): the engine runs the read-modify-write under the key's cluster-wide lock.
                try
                {
                    DataTypeContext context = await EngineContextAsync(state, ct).ConfigureAwait(false);
                    StringIncrementResult result = await _Engine.StringIncrementAsync(context, new StringIncrementRequest { Key = key, Delta = delta }, ct).ConfigureAwait(false);
                    return RespWire.Integer(result.Value);
                }
                catch (CommandException e)
                {
                    return RespWire.Error(e.Message);
                }
            }

            string container = await ContainerNameAsync(state, ct).ConfigureAwait(false);
            SemaphoreSlim gate = _KeyLocks.GetOrAdd(container + "\n" + key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                byte[]? current = await ReadValueAsync(state, key, ct).ConfigureAwait(false);
                long value = 0;
                if (current != null)
                {
                    string text = Encoding.Latin1.GetString(current);
                    if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                        return RespWire.Error("ERR value is not an integer or out of range");
                }
                value += delta;
                // Redis INCR-family commands modify the value in place and keep the key's TTL.
                await WriteValueAsync(state, key, RespWire.ToBytes(value.ToString(CultureInfo.InvariantCulture)), false, false, ObjectExpiry.Keep, ct).ConfigureAwait(false);
                return RespWire.Integer(value);
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task<byte[]> IncrByFloatAsync(RespConnectionState state, List<string> args, CancellationToken ct)
        {
            if (args.Count < 3) return RespWire.Error("ERR wrong number of arguments for 'incrbyfloat'");
            string key = args[1];
            if (!double.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double delta))
                return RespWire.Error("ERR value is not a valid float");
            if (_Engine != null)
            {
                if (Double.IsNaN(delta) || Double.IsInfinity(delta)) return RespWire.Error("ERR increment would produce NaN or Infinity");
                try
                {
                    DataTypeContext context = await EngineContextAsync(state, ct).ConfigureAwait(false);
                    StringIncrementFloatResult result = await _Engine.StringIncrementFloatAsync(context, new StringIncrementFloatRequest { Key = args[1], Delta = delta }, ct).ConfigureAwait(false);
                    return RespWire.BulkString(result.Text);
                }
                catch (CommandException e)
                {
                    return RespWire.Error(e.Message);
                }
            }

            string container = await ContainerNameAsync(state, ct).ConfigureAwait(false);
            SemaphoreSlim gate = _KeyLocks.GetOrAdd(container + "\n" + key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                byte[]? current = await ReadValueAsync(state, key, ct).ConfigureAwait(false);
                double value = 0;
                if (current != null)
                {
                    if (!double.TryParse(Encoding.Latin1.GetString(current), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                        return RespWire.Error("ERR value is not a valid float");
                }
                value += delta;
                string text = value.ToString("R", CultureInfo.InvariantCulture);
                await WriteValueAsync(state, key, RespWire.ToBytes(text), false, false, ObjectExpiry.Keep, ct).ConfigureAwait(false);
                return RespWire.BulkString(text);
            }
            finally
            {
                gate.Release();
            }
        }

        #endregion

        #region Private-Methods-Helpers

        private async Task<DataTypeContext> EngineContextAsync(RespConnectionState state, CancellationToken ct)
        {
            await EnsureContainerAsync(state, ct).ConfigureAwait(false);
            string name = await ContainerNameAsync(state, ct).ConfigureAwait(false);
            Container? container = await _Db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false);
            if (container == null) throw new CommandException("ERR container " + name + " not found");
            return new DataTypeContext(new DataTypeContainer(container.Id, container.Name, state.DatabaseIndex));
        }

        private async Task<string> ContainerNameAsync(RespConnectionState state, CancellationToken ct)
        {
            // Resolved once per SELECT and cached on the connection: a container that claims this RESP
            // database index is addressed by name; otherwise fall back to the default {prefix}{index}. This
            // is the only way a numeric RESP SELECT can reach an arbitrarily named container, since the
            // Redis protocol addresses databases by integer only.
            if (state.ResolvedForIndex == state.DatabaseIndex && state.ResolvedContainer != null)
            {
                return state.ResolvedContainer;
            }

            Container? mapped = await _Db.Containers.ReadByRespDatabaseIndexAsync(state.DatabaseIndex, ct).ConfigureAwait(false);
            string name = mapped != null ? mapped.Name : _Settings.ContainerPrefix + state.DatabaseIndex;
            state.ResolvedContainer = name;
            state.ResolvedForIndex = state.DatabaseIndex;
            return name;
        }

        private async Task EnsureContainerAsync(RespConnectionState state, CancellationToken ct)
        {
            string name = await ContainerNameAsync(state, ct).ConfigureAwait(false);

            // The mapped container is created once per database index; caching that avoids a database
            // round trip on every write.
            if (_KnownContainers.ContainsKey(name)) return;

            if (!await _Containers.ExistsAsync(name, ct).ConfigureAwait(false))
            {
                try
                {
                    await _Containers.CreateAsync(new ContainerCreateRequest { Name = name }, ct).ConfigureAwait(false);
                }
                catch (PepperXException)
                {
                    // Concurrent creation; ignore.
                }
            }

            _KnownContainers[name] = true;
        }

        private async Task<byte[]?> ReadValueAsync(RespConnectionState state, string key, CancellationToken ct)
        {
            try
            {
                await using (ObjectReadHandle? handle = await _Reads.ReadAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), key, null, null, ct).ConfigureAwait(false))
                {
                    if (handle == null) return null;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                        return ms.ToArray();
                    }
                }
            }
            catch (ContainerNotFoundException)
            {
                return null;
            }
        }

        private async Task<bool> WriteValueAsync(RespConnectionState state, string key, byte[] value, bool nx, bool xx, ObjectExpiry expiry, CancellationToken ct)
        {
            await EnsureContainerAsync(state, ct).ConfigureAwait(false);
            string container = await ContainerNameAsync(state, ct).ConfigureAwait(false);

            if (xx && !await _Reads.ExistsAsync(container, key, ct).ConfigureAwait(false)) return false;

            try
            {
                using (MemoryStream ms = new MemoryStream(value))
                {
                    await _Writes.WriteAsync(container, key, ms, Constants.OctetStreamContentType, null, null, null, nx, ct, null, expiry).ConfigureAwait(false);
                }
                return true;
            }
            catch (ObjectAlreadyExistsException)
            {
                return false;
            }
        }

        private async Task<ExpiryUpdateResult> SetExpiryAsync(RespConnectionState state, string key, DateTime? expiresUtc, ExpiryConditionEnum condition, CancellationToken ct)
        {
            try
            {
                return await _Expiry.SetExpiryAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), key, expiresUtc, condition, ct).ConfigureAwait(false);
            }
            catch (ContainerNotFoundException)
            {
                return new ExpiryUpdateResult();
            }
        }

        private async Task<ObjectMetadata?> ReadMetadataSafeAsync(RespConnectionState state, string key, CancellationToken ct)
        {
            try
            {
                return await _Reads.ReadMetadataAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), key, ct).ConfigureAwait(false);
            }
            catch (ContainerNotFoundException)
            {
                return null;
            }
        }

        private static byte[] NullOrBulk(RespConnectionState state, byte[]? value)
        {
            return value == null ? RespWire.Null(state.Resp3) : RespWire.BulkString(value);
        }

        private static bool TryParseInteger(string text, out long value)
        {
            return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        // Convert a Redis expire option and amount to an absolute UTC time. EX/PX are relative seconds or
        // milliseconds; EXAT/PXAT are Unix seconds or milliseconds. Returns null when the result overflows.
        private static DateTime? ResolveExpireTime(string option, long amount)
        {
            const long maxUnixMs = 253402300799999; // 9999-12-31T23:59:59.999Z
            long unitMs = (option == "EX" || option == "EXAT") ? 1000 : 1;
            if (amount > Int64.MaxValue / 1000 || amount < Int64.MinValue / 1000) return null;
            long ms = amount * unitMs;

            if (option == "EXAT" || option == "PXAT")
            {
                if (ms > maxUnixMs) return null;
                if (ms < 0) ms = 0;
                return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
            }

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (ms > maxUnixMs - nowMs) return null;
            long target = nowMs + ms;
            if (target < 0) target = 0;
            return DateTimeOffset.FromUnixTimeMilliseconds(target).UtcDateTime;
        }

        private async Task<bool> DeleteValueAsync(RespConnectionState state, string key, CancellationToken ct)
        {
            try
            {
                return await _Deletes.DeleteAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), key, ct).ConfigureAwait(false);
            }
            catch (ContainerNotFoundException)
            {
                return false;
            }
        }

        private async Task<long> CountAsync(RespConnectionState state, CancellationToken ct)
        {
            Container? container = await _Db.Containers.ReadByNameAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            if (container == null) return 0;
            return await _Db.Extents.CountActiveAsync(container.Id, ct).ConfigureAwait(false);
        }

        private async Task<byte[]> FlushDbAsync(RespConnectionState state, CancellationToken ct)
        {
            Container? container = await _Db.Containers.ReadByNameAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            if (container != null) await _Deletes.BulkDeleteContainerAsync(container.Id, ct).ConfigureAwait(false);
            return RespWire.SimpleString("OK");
        }

        private async Task<List<string>> ListKeysAsync(RespConnectionState state, CancellationToken ct)
        {
            List<string> keys = new List<string>();
            Container? container = await _Db.Containers.ReadByNameAsync(await ContainerNameAsync(state, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            if (container == null) return keys;

            string? continuation = null;
            while (true)
            {
                EnumerationQuery query = new EnumerationQuery { MaxResults = 500, Ordering = EnumerationOrderEnum.CreatedAscending, ContinuationToken = continuation };
                EnumerationResult<Extent> page = await _Db.Extents.EnumerateAsync(container.Id, query, ct).ConfigureAwait(false);
                foreach (Extent extent in page.Objects) keys.Add(extent.Key);
                if (page.EndOfResults || page.ContinuationToken == null) break;
                continuation = page.ContinuationToken;
            }

            return keys;
        }

        private static List<string> ExtractArgs(object? value)
        {
            List<string> args = new List<string>();
            if (value is object[] array)
            {
                foreach (object? element in array) args.Add(element?.ToString() ?? string.Empty);
            }
            else if (value is System.Collections.IEnumerable enumerable && value is not string)
            {
                foreach (object? element in enumerable) args.Add(element?.ToString() ?? string.Empty);
            }
            return args;
        }

        private static long ParseLong(List<string> args, int index, long fallback)
        {
            if (index < args.Count && long.TryParse(args[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)) return value;
            return fallback;
        }

        private static bool GlobMatch(string pattern, string text)
        {
            if (pattern == "*") return true;
            return GlobMatchAt(pattern, 0, text, 0);
        }

        private static bool GlobMatchAt(string pattern, int p, string text, int t)
        {
            while (p < pattern.Length)
            {
                char pc = pattern[p];
                if (pc == '*')
                {
                    while (p < pattern.Length && pattern[p] == '*') p++;
                    if (p == pattern.Length) return true;
                    for (int i = t; i <= text.Length; i++)
                    {
                        if (GlobMatchAt(pattern, p, text, i)) return true;
                    }
                    return false;
                }
                if (t >= text.Length) return false;
                if (pc == '?' || pc == text[t]) { p++; t++; continue; }
                return false;
            }
            return t == text.Length;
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
