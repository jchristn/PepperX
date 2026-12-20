namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Requests;

    /// <summary>
    /// <c>CONFIG GET</c> and <c>CONFIG SET</c> over the RESP-visible settings: the §4 keys that map to Redis
    /// parameters (<c>maxmemory</c>, <c>maxmemory-policy</c>, <c>maxmemory-samples</c>, <c>lfu-log-factor</c>,
    /// <c>lfu-decay-time</c>, <c>notify-keyspace-events</c>, <c>stream-node-max-entries</c>,
    /// <c>proto-max-bulk-len</c>) change live; the read-only parameters clients probe (<c>databases</c>,
    /// <c>port</c>, <c>save</c>, <c>appendonly</c>, the encoding thresholds, ...) report fixed values and refuse
    /// changes as Redis refuses an immutable parameter. Error texts are Redis 8.12.1's.
    /// </summary>
    public sealed class RespConfigCommands
    {
        #region Private-Members

        private readonly RespProtocolHandler _Handler;
        private readonly List<Parameter> _Parameters = new List<Parameter>();
        private static readonly Dictionary<string, string> _ClusterNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["maxmemory-samples"] = nameof(UpdateSettingsRequest.MemoryEvictionSampleSize),
            ["notify-keyspace-events"] = nameof(UpdateSettingsRequest.RespNotifyKeyspaceEvents),
            ["stream-node-max-entries"] = nameof(UpdateSettingsRequest.RespStreamNodeMaxEntries),
            ["stream-node-max-bytes"] = nameof(UpdateSettingsRequest.RespStreamNodeMaxBytes),
            ["busy-reply-threshold"] = nameof(UpdateSettingsRequest.ScriptingBusyReplyThresholdMs)
        };
        private readonly object _SetLock = new object();
        private string _Timeout = "0";
        private string _Save = String.Empty;
        private string _MaxClients = "10000";
        private string _Hz = "10";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">The RESP handler.</param>
        internal RespConfigCommands(RespProtocolHandler handler)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            Build();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>CONFIG GET pattern [pattern ...]</c>: matching parameters as a map (RESP3) or flat pairs (RESP2).
        /// </summary>
        /// <param name="args">Arguments (index 2 onwards are patterns).</param>
        /// <returns>Reply.</returns>
        public CommandReply Get(IReadOnlyList<byte[]> args)
        {
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 2; i < args.Count; i++)
            {
                byte[] pattern = args[i];
                bool literal = pattern.AsSpan().IndexOfAny((byte)'*', (byte)'?', (byte)'[') < 0;
                foreach (Parameter p in _Parameters)
                {
                    foreach (string? name in new string?[] { p.Name, p.Alias })
                    {
                        if (name == null || !GlobPattern.IsMatch(pattern, Encoding.ASCII.GetBytes(name), true)) continue;
                        if (!seen.Add(name)) continue;
                        // Redis repeats a name without wildcards as the caller wrote it.
                        entries.Add(new KeyValuePair<CommandReply, CommandReply>(literal ? CommandReply.Bulk(pattern) : CommandReply.Bulk(name), CommandReply.Bulk(p.Get())));
                    }
                }
            }
            return CommandReply.MapOf(entries);
        }

        /// <summary>
        /// <c>CONFIG SET parameter value [parameter value ...]</c>: validates every pair, then applies them all.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <returns>Reply.</returns>
        public CommandReply Set(IReadOnlyList<byte[]> args)
        {
            if (args.Count % 2 != 0) return CommandReply.Error(PepperX.Core.DataTypes.Engine.RedisErrors.Syntax);

            List<Parameter> targets = new List<Parameter>();
            List<string> values = new List<string>();
            List<string> names = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 2; i + 1 < args.Count; i += 2)
            {
                string name = Encoding.UTF8.GetString(args[i]).ToLowerInvariant();
                Parameter? p = Find(name);
                if (p == null) return CommandReply.Error("ERR Unknown option or number of arguments for CONFIG SET - '" + Encoding.UTF8.GetString(args[i]) + "'");
                if (!seen.Add(p.Name)) return Failed(name, "duplicate parameter");
                targets.Add(p);
                names.Add(name);
                values.Add(Encoding.UTF8.GetString(args[i + 1]));
            }

            lock (_SetLock)
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    if (targets[i].Validate == null) return Failed(names[i], "can't set immutable config");
                    string? error = targets[i].Validate!(values[i]);
                    if (error != null) return Failed(names[i], error);
                    if (_ClusterNames.TryGetValue(targets[i].Name, out string? setting) && !IsSame(values[i], targets[i].Get()) && _Handler.SettingsUpdates?.IsSetForCluster(setting) == true)
                        return Failed(names[i], "it is set for the whole cluster; change it with PUT /v1.0/admin/settings?scope=cluster, or release it with DELETE /v1.0/admin/settings/cluster/" + setting);
                }
                for (int i = 0; i < targets.Count; i++) targets[i].Apply!(values[i]);
            }
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>CONFIG HELP</c>.
        /// </summary>
        /// <returns>Reply.</returns>
        public static CommandReply Help()
        {
            return DataTypeCommandParser.HelpReply("CONFIG", new string[]
            {
                "GET <pattern>",
                "    Return parameters matching the glob-like <pattern> and their values.",
                "SET <directive> <value>",
                "    Set the configuration <directive> to <value>.",
                "RESETSTAT",
                "    Reset statistics reported by the INFO command.",
                "REWRITE",
                "    Rewrite the configuration file."
            });
        }

        /// <summary>
        /// Parse a Redis memory value (<c>100</c>, <c>1k</c>, <c>1kb</c>, <c>5mb</c>, <c>2gb</c>): <c>k</c>, <c>m</c>,
        /// and <c>g</c> are powers of 1000, <c>kb</c>, <c>mb</c>, and <c>gb</c> powers of 1024, case-insensitive.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="bytes">Bytes.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseMemory(string text, out long bytes)
        {
            bytes = 0;
            if (String.IsNullOrEmpty(text)) return false;
            string lower = text.ToLowerInvariant();
            long multiplier = 1;
            string digits = lower;
            string[] suffixes = new string[] { "kb", "mb", "gb", "k", "m", "g", "b" };
            long[] multipliers = new long[] { 1024, 1024 * 1024, 1024L * 1024 * 1024, 1000, 1000 * 1000, 1000L * 1000 * 1000, 1 };
            for (int i = 0; i < suffixes.Length; i++)
            {
                if (lower.EndsWith(suffixes[i], StringComparison.Ordinal))
                {
                    multiplier = multipliers[i];
                    digits = lower.Substring(0, lower.Length - suffixes[i].Length);
                    break;
                }
            }
            long value;
            if (digits.Length == 0 || !Int64.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value)) return false;
            if (value > Int64.MaxValue / multiplier) return false;
            bytes = value * multiplier;
            return true;
        }

        #endregion

        #region Private-Methods

        private static CommandReply Failed(string name, string reason)
        {
            return CommandReply.Error("ERR CONFIG SET failed (possibly related to argument '" + name + "') - " + reason);
        }

        private static bool IsSame(string one, string other)
        {
            if (one == other) return true;
            if (TryParseMemory(one, out long oneBytes) && TryParseMemory(other, out long otherBytes)) return oneBytes == otherBytes;
            return KeyspaceEventFlags.TryParse(one, out KeyspaceEventClassEnum oneFlags) && KeyspaceEventFlags.TryParse(other, out KeyspaceEventClassEnum otherFlags) && oneFlags == otherFlags;
        }

        private Parameter? Find(string name)
        {
            foreach (Parameter p in _Parameters)
            {
                if (p.Name == name || p.Alias == name) return p;
            }
            return null;
        }

        private void Build()
        {
            MemoryStore? store = _Handler.Store;

            Add("maxmemory", () => (store != null ? store.MaxMemoryBytes : 0).ToString(CultureInfo.InvariantCulture),
                (string v) =>
                {
                    long bytes;
                    if (!TryParseMemory(v, out bytes)) return "argument must be a memory value";
                    if (store == null) return "maxmemory applies to Memory mode only; Durable mode has no memory limit";
                    return null;
                },
                (string v) =>
                {
                    long bytes;
                    TryParseMemory(v, out bytes);
                    _Handler.Settings.Storage.Memory.MaxMemoryBytes = bytes;
                    store!.ApplySettings(_Handler.Settings.Storage.Memory);
                });

            Add("maxmemory-policy", () => store != null ? EvictionPolicyNames.ToRedisName(store.EvictionPolicy) : "noeviction",
                (string v) =>
                {
                    EvictionPolicyEnum policy;
                    if (!EvictionPolicyNames.TryParse(v, out policy) || v.IndexOf('-') < 0 && !String.Equals(v, "noeviction", StringComparison.OrdinalIgnoreCase))
                    {
                        return "argument(s) must be one of the following: volatile-lru, volatile-lfu, volatile-random, volatile-ttl, allkeys-lru, allkeys-lfu, allkeys-random, noeviction";
                    }
                    if (store == null) return "maxmemory-policy applies to Memory mode only";
                    return null;
                },
                (string v) =>
                {
                    _Handler.Settings.Storage.Memory.EvictionPolicy = v.ToLowerInvariant();
                    store!.ApplySettings(_Handler.Settings.Storage.Memory);
                });

            Add("maxmemory-samples", () => (store != null ? store.EvictionSampleSize : _Handler.Settings.Storage.Memory.EvictionSampleSize).ToString(CultureInfo.InvariantCulture),
                (string v) => IntegerInRange(v, 1, 64),
                (string v) =>
                {
                    _Handler.Settings.Storage.Memory.EvictionSampleSize = Int32.Parse(v, CultureInfo.InvariantCulture);
                    store?.ApplySettings(_Handler.Settings.Storage.Memory);
                });

            Add("lfu-log-factor", () => (store != null ? store.LfuLogFactor : 10).ToString(CultureInfo.InvariantCulture),
                (string v) => IntegerInRange(v, 0, Int32.MaxValue),
                (string v) =>
                {
                    if (store != null) store.LfuLogFactor = Int32.Parse(v, CultureInfo.InvariantCulture);
                });

            Add("lfu-decay-time", () => (store != null ? store.LfuDecayMinutes : 1).ToString(CultureInfo.InvariantCulture),
                (string v) => IntegerInRange(v, 0, Int32.MaxValue),
                (string v) =>
                {
                    if (store != null) store.LfuDecayMinutes = Int32.Parse(v, CultureInfo.InvariantCulture);
                });

            Add("notify-keyspace-events", () => _Handler.Settings.Resp.NotifyKeyspaceEvents,
                (string v) =>
                {
                    KeyspaceEventClassEnum flags;
                    return KeyspaceEventFlags.TryParse(v, out flags) ? null : KeyspaceEventFlags.InvalidCharacterMessage;
                },
                (string v) => _Handler.Settings.Resp.NotifyKeyspaceEvents = v);

            Add("stream-node-max-entries", () => _Handler.Settings.Resp.StreamNodeMaxEntries.ToString(CultureInfo.InvariantCulture),
                (string v) => IntegerInRange(v, 0, 1000000),
                (string v) => _Handler.Settings.Resp.StreamNodeMaxEntries = Int32.Parse(v, CultureInfo.InvariantCulture));

            Add("stream-node-max-bytes", () => _Handler.Settings.Resp.StreamNodeMaxBytes.ToString(CultureInfo.InvariantCulture),
                (string v) =>
                {
                    long bytes;
                    if (TryParseMemory(v, out bytes)) return null;
                    // Redis parses an unsigned 64-bit value and then checks the range.
                    return IsUnsignedMemory(v) ? "argument must be between 0 and 9223372036854775807 inclusive" : "argument must be a memory value";
                },
                (string v) =>
                {
                    long bytes;
                    TryParseMemory(v, out bytes);
                    _Handler.Settings.Resp.StreamNodeMaxBytes = bytes;
                });

            Add("proto-max-bulk-len", () => _Handler.Settings.Resp.MaxValueBytes.ToString(CultureInfo.InvariantCulture),
                (string v) =>
                {
                    long bytes;
                    if (!TryParseMemory(v, out bytes)) return "argument must be a memory value";
                    if (bytes < 1024 * 1024) return "argument must be between 1048576 and 9223372036854775807 inclusive";
                    return null;
                },
                (string v) =>
                {
                    long bytes;
                    TryParseMemory(v, out bytes);
                    _Handler.Settings.Resp.MaxValueBytes = bytes;
                });

            Add("busy-reply-threshold", () => _Handler.Settings.Resp.Scripting.BusyReplyThresholdMs.ToString(CultureInfo.InvariantCulture),
                (string v) =>
                {
                    string? error = IntegerInRange(v, 0, Int64.MaxValue);
                    if (error != null) return error;
                    return Int64.Parse(v, CultureInfo.InvariantCulture) > Int32.MaxValue ? "argument must be at most " + Int32.MaxValue.ToString(CultureInfo.InvariantCulture) : null;
                },
                (string v) =>
                {
                    _Handler.Settings.Resp.Scripting.BusyReplyThresholdMs = Int32.Parse(v, CultureInfo.InvariantCulture);
                    if (store != null) store.BusyReplyThresholdMs = _Handler.Settings.Resp.Scripting.BusyReplyThresholdMs;
                }, "lua-time-limit");

            Add("timeout", () => _Timeout, (string v) => IntegerInRange(v, 0, Int32.MaxValue), (string v) => _Timeout = v);
            Add("maxclients", () => _MaxClients, (string v) => IntegerInRange(v, 1, Int32.MaxValue), (string v) => _MaxClients = v);
            Add("hz", () => _Hz, (string v) => IntegerInRange(v, 0, Int32.MaxValue), (string v) => _Hz = Math.Clamp(Int32.Parse(v, CultureInfo.InvariantCulture), 1, 500).ToString(CultureInfo.InvariantCulture));
            Add("save", () => _Save, (string v) => null, (string v) => _Save = v);

            ReadOnly("databases", () => _Handler.Settings.Resp.DatabaseCount.ToString(CultureInfo.InvariantCulture));
            ReadOnly("port", () => _Handler.Settings.Resp.Port.ToString(CultureInfo.InvariantCulture));
            ReadOnly("bind", () => "* -::*");
            ReadOnly("appendonly", () => "no");
            ReadOnly("cluster-enabled", () => "no");
            ReadOnly("replica-read-only", () => "yes", "slave-read-only");
            ReadOnly("lazyfree-lazy-user-flush", () => "no");
            ReadOnly("hash-max-listpack-entries", () => "512", "hash-max-ziplist-entries");
            ReadOnly("hash-max-listpack-value", () => "64", "hash-max-ziplist-value");
            ReadOnly("set-max-intset-entries", () => "512");
            ReadOnly("set-max-listpack-entries", () => "128");
            ReadOnly("set-max-listpack-value", () => "64");
            ReadOnly("zset-max-listpack-entries", () => "128", "zset-max-ziplist-entries");
            ReadOnly("zset-max-listpack-value", () => "64", "zset-max-ziplist-value");
            ReadOnly("list-max-listpack-size", () => "-2", "list-max-ziplist-size");
            ReadOnly("list-compress-depth", () => "0");
        }

        private static bool IsUnsignedMemory(string text)
        {
            // Digits with an optional unit, too large for a signed 64-bit value (Redis answers these with the range
            // message, whatever the overflow).
            if (String.IsNullOrEmpty(text)) return false;
            string lower = text.ToLowerInvariant();
            string[] suffixes = new string[] { "kb", "mb", "gb", "k", "m", "g", "b" };
            string digits = lower;
            for (int i = 0; i < suffixes.Length; i++)
            {
                if (lower.EndsWith(suffixes[i], StringComparison.Ordinal))
                {
                    digits = lower.Substring(0, lower.Length - suffixes[i].Length);
                    break;
                }
            }
            if (digits.Length == 0) return false;
            foreach (char c in digits)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        private static string? IntegerInRange(string v, long min, long max)
        {
            long value;
            if (!Int64.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)) return "argument couldn't be parsed into an integer";
            if (value < min || value > max) return "argument must be between " + min.ToString(CultureInfo.InvariantCulture) + " and " + max.ToString(CultureInfo.InvariantCulture) + " inclusive";
            return null;
        }

        private void Add(string name, Func<string> get, Func<string, string?> validate, Action<string> apply, string? alias = null)
        {
            _Parameters.Add(new Parameter(name, alias, get, validate, apply));
        }

        private void ReadOnly(string name, Func<string> get, string? alias = null)
        {
            _Parameters.Add(new Parameter(name, alias, get, null, null));
        }

        #endregion

        #region Private-Classes

        private sealed class Parameter
        {
            public string Name { get; }

            public string? Alias { get; }

            public Func<string> Get { get; }

            public Func<string, string?>? Validate { get; }

            public Action<string>? Apply { get; }

            public Parameter(string name, string? alias, Func<string> get, Func<string, string?>? validate, Action<string>? apply)
            {
                Name = name;
                Alias = alias;
                Get = get;
                Validate = validate;
                Apply = apply;
            }
        }

        #endregion
    }
}
