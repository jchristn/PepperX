namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Scripting.Functions;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// Builds <c>INFO</c> with Redis's section names, field names, and layout, filled with PepperX's real values:
    /// <c>server</c> (with <c>pepperx_mode</c> and <c>pepperx_version</c>), <c>clients</c>, <c>memory</c> (the
    /// Memory-mode accountant and limit, or process memory in Durable mode), <c>persistence</c> (PostgreSQL and
    /// snapshots in Durable mode, disabled in Memory mode), <c>stats</c>, <c>replication</c>, <c>cpu</c>,
    /// <c>modules</c>, <c>commandstats</c>, <c>errorstats</c>, <c>cluster</c>, and <c>keyspace</c>.
    /// </summary>
    public sealed class RespInfoBuilder
    {
        #region Public-Members

        /// <summary>
        /// The Redis version PepperX reports (the pinned parity baseline, D4).
        /// </summary>
        public static string RedisVersion => "8.12.1";

        #endregion

        #region Private-Members

        private static readonly string[] _DefaultSections = new string[] { "server", "clients", "memory", "persistence", "stats", "replication", "cpu", "modules", "errorstats", "cluster", "keyspace" };
        private static readonly string[] _AllSections = new string[] { "server", "clients", "memory", "persistence", "stats", "replication", "cpu", "modules", "commandstats", "errorstats", "cluster", "keyspace" };

        private readonly RespProtocolHandler _Handler;
        private readonly string _RunId;
        private long _PeakMemory = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">The RESP handler.</param>
        internal RespInfoBuilder(RespProtocolHandler handler)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _RunId = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>INFO [section ...]</c>: a bulk string in RESP2, a verbatim <c>txt</c> string in RESP3.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public async Task<CommandReply> InfoAsync(IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            List<string> sections = new List<string>();
            if (args.Count == 1)
            {
                sections.AddRange(_DefaultSections);
            }
            else
            {
                for (int i = 1; i < args.Count; i++)
                {
                    string s = Encoding.UTF8.GetString(args[i]).ToLowerInvariant();
                    if (s == "all") AddAll(sections, _DefaultSections, "commandstats");
                    else if (s == "everything") AddAll(sections, _AllSections, null);
                    else if (s == "default") AddAll(sections, _DefaultSections, null);
                    else if (!sections.Contains(s)) sections.Add(s);
                }
                sections = Order(sections);
            }

            StringBuilder sb = new StringBuilder();
            int written = 0;
            foreach (string section in sections)
            {
                string? body = await SectionAsync(section, state, token).ConfigureAwait(false);
                if (body == null) continue;
                if (written++ > 0) sb.Append("\r\n");
                sb.Append(body);
            }

            string text = sb.ToString();
            if (state.Resp3) return CommandReply.Verbatim("txt", text);
            return CommandReply.Bulk(text);
        }

        /// <summary>
        /// Redis's human-readable byte count (<c>0B</c>, <c>1.50K</c>, <c>26.67M</c>).
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Text.</returns>
        public static string Human(long bytes)
        {
            double d = bytes;
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + "B";
            string[] units = new string[] { "K", "M", "G", "T", "P", "E" };
            int unit = -1;
            while (d >= 1024 && unit < units.Length - 1)
            {
                d /= 1024;
                unit++;
            }
            return d.ToString("0.00", CultureInfo.InvariantCulture) + units[unit];
        }

        #endregion

        #region Private-Methods

        private static void AddAll(List<string> target, string[] sections, string? also)
        {
            foreach (string s in sections)
            {
                if (!target.Contains(s)) target.Add(s);
            }
            if (also != null && !target.Contains(also)) target.Add(also);
        }

        private static List<string> Order(List<string> requested)
        {
            // Redis prints sections in its own order, whatever order they were asked in.
            List<string> ordered = new List<string>();
            foreach (string s in _AllSections)
            {
                if (requested.Contains(s)) ordered.Add(s);
            }
            return ordered;
        }

        private async Task<string?> SectionAsync(string section, RespConnectionState state, CancellationToken token)
        {
            switch (section)
            {
                case "server": return Server();
                case "clients": return Clients();
                case "memory": return Memory();
                case "persistence": return Persistence();
                case "stats": return Stats();
                case "replication": return Replication();
                case "cpu": return Cpu();
                case "modules": return "# Modules\r\n";
                case "commandstats": return CommandStats();
                case "errorstats": return ErrorStats();
                case "cluster": return "# Cluster\r\ncluster_enabled:0\r\n";
                case "keyspace": return await KeyspaceAsync(token).ConfigureAwait(false);
                default: return null;
            }
        }

        private string Server()
        {
            DateTime now = DateTime.UtcNow;
            long uptime = (long)(now - _Handler.StartedUtc).TotalSeconds;
            long micros = (now.Ticks - DateTime.UnixEpoch.Ticks) / 10;
            StringBuilder sb = new StringBuilder("# Server\r\n");
            Line(sb, "redis_version", RedisVersion);
            Line(sb, "redis_git_sha1", "00000000");
            Line(sb, "redis_git_dirty", "0");
            Line(sb, "redis_build_id", "0");
            Line(sb, "redis_mode", "standalone");
            Line(sb, "os", RuntimeInformation.OSDescription + " " + RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant());
            Line(sb, "arch_bits", (IntPtr.Size * 8).ToString(CultureInfo.InvariantCulture));
            Line(sb, "multiplexing_api", "dotnet");
            Line(sb, "process_id", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            Line(sb, "process_supervised", "no");
            Line(sb, "run_id", _RunId);
            Line(sb, "tcp_port", _Handler.Settings.Resp.Port.ToString(CultureInfo.InvariantCulture));
            Line(sb, "server_time_usec", micros.ToString(CultureInfo.InvariantCulture));
            Line(sb, "uptime_in_seconds", uptime.ToString(CultureInfo.InvariantCulture));
            Line(sb, "uptime_in_days", (uptime / 86400).ToString(CultureInfo.InvariantCulture));
            Line(sb, "hz", "10");
            Line(sb, "configured_hz", "10");
            Line(sb, "executable", Environment.ProcessPath ?? String.Empty);
            Line(sb, "config_file", String.Empty);
            Line(sb, "pepperx_version", Constants.ProductVersion);
            Line(sb, "pepperx_mode", _Handler.Mode == ServerModeEnum.Memory ? "memory" : "durable");
            Line(sb, "pepperx_node_id", _Handler.NodeId);
            return sb.ToString();
        }

        private string Clients()
        {
            StringBuilder sb = new StringBuilder("# Clients\r\n");
            Line(sb, "connected_clients", _Handler.Connections.Count.ToString(CultureInfo.InvariantCulture));
            Line(sb, "cluster_connections", "0");
            Line(sb, "maxclients", "10000");
            Line(sb, "client_recent_max_input_buffer", "0");
            Line(sb, "client_recent_max_output_buffer", "0");
            long pubsubClients = 0;
            long watchingClients = 0;
            long watchedKeys = 0;
            foreach (RespConnectionState c in _Handler.Connections)
            {
                if (c.Subscriber != null && c.Subscriber.TotalCount > 0) pubsubClients++;
                int watches = c.Transaction.Watches.Count;
                if (watches > 0)
                {
                    watchingClients++;
                    watchedKeys += watches;
                }
            }
            int blocked = _Handler.Blocking.BlockedCount;
            Line(sb, "blocked_clients", blocked.ToString(CultureInfo.InvariantCulture));
            Line(sb, "tracking_clients", "0");
            Line(sb, "pubsub_clients", pubsubClients.ToString(CultureInfo.InvariantCulture));
            Line(sb, "watching_clients", watchingClients.ToString(CultureInfo.InvariantCulture));
            Line(sb, "clients_in_timeout_table", blocked.ToString(CultureInfo.InvariantCulture));
            Line(sb, "total_watched_keys", watchedKeys.ToString(CultureInfo.InvariantCulture));
            Line(sb, "total_blocking_keys", _Handler.Blocking.BlockingKeyCount.ToString(CultureInfo.InvariantCulture));
            Line(sb, "total_blocking_keys_on_nokey", "0");
            return sb.ToString();
        }

        private string Memory()
        {
            MemoryStore? store = _Handler.Store;
            long rss = Process.GetCurrentProcess().WorkingSet64;
            long used = store != null ? store.Accountant.UsedBytes : GC.GetTotalMemory(false);
            long peak = InterlockedMax(used);
            long max = store != null ? store.MaxMemoryBytes : 0;
            string policy = store != null ? EvictionPolicyNames.ToRedisName(store.EvictionPolicy) : "noeviction";
            long total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

            StringBuilder sb = new StringBuilder("# Memory\r\n");
            Line(sb, "used_memory", used.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_human", Human(used));
            Line(sb, "used_memory_rss", rss.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_rss_human", Human(rss));
            Line(sb, "used_memory_peak", peak.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_peak_human", Human(peak));
            Line(sb, "used_memory_peak_perc", (peak == 0 ? 100.0 : used * 100.0 / peak).ToString("0.00", CultureInfo.InvariantCulture) + "%");
            if (store != null)
            {
                Line(sb, "used_memory_dataset", store.Accountant.EntryBytes.ToString(CultureInfo.InvariantCulture));
                Line(sb, "used_memory_staged", store.Accountant.StagedBytes.ToString(CultureInfo.InvariantCulture));
            }
            Line(sb, "total_system_memory", total.ToString(CultureInfo.InvariantCulture));
            Line(sb, "total_system_memory_human", Human(total));
            // PepperX keeps no Lua state between scripts that counts as a script's own memory, so the VM fields show what running
            // scripts have reserved.
            ScriptService? scripts = _Handler.Scripts;
            long vm = scripts != null ? scripts.Admission.Memory.ReservedBytes : 0;
            long cached = scripts != null ? scripts.Cache.Bytes : 0;
            Line(sb, "used_memory_lua", vm.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_vm_eval", vm.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_lua_human", Human(vm));
            Line(sb, "used_memory_scripts_eval", cached.ToString(CultureInfo.InvariantCulture));
            Line(sb, "number_of_cached_scripts", (scripts != null ? scripts.Cache.Count : 0).ToString(CultureInfo.InvariantCulture));
            FunctionCatalog functions = scripts != null ? scripts.Functions.Cached(String.Empty) : FunctionCatalog.Empty;
            Line(sb, "number_of_functions", functions.FunctionCount.ToString(CultureInfo.InvariantCulture));
            Line(sb, "number_of_libraries", functions.Libraries.Count.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_vm_functions", "0");
            Line(sb, "used_memory_vm_total", vm.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_vm_total_human", Human(vm));
            Line(sb, "used_memory_functions", functions.Bytes.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_scripts", cached.ToString(CultureInfo.InvariantCulture));
            Line(sb, "used_memory_scripts_human", Human(cached));
            Line(sb, "script_unread_reply_bytes", (scripts != null ? scripts.Admission.Unread.TotalBytes : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "script_unread_replies_closed", (scripts != null ? scripts.Admission.Unread.Closed : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "maxmemory", max.ToString(CultureInfo.InvariantCulture));
            Line(sb, "maxmemory_human", Human(max));
            Line(sb, "maxmemory_policy", policy);
            Line(sb, "mem_fragmentation_ratio", (used == 0 ? 0.0 : (double)rss / used).ToString("0.00", CultureInfo.InvariantCulture));
            Line(sb, "mem_allocator", "dotnet-gc");
            Line(sb, "lazyfree_pending_objects", "0");
            if (store != null)
            {
                Line(sb, "pepperx_memory_keys", store.Keys.Count.ToString(CultureInfo.InvariantCulture));
                Line(sb, "pepperx_memory_oom_rejections", store.Statistics.OomRejections.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private long InterlockedMax(long value)
        {
            while (true)
            {
                long current = Interlocked.Read(ref _PeakMemory);
                if (value <= current) return current;
                if (Interlocked.CompareExchange(ref _PeakMemory, value, current) == current) return value;
            }
        }

        private string Persistence()
        {
            bool durable = _Handler.Mode == ServerModeEnum.Durable;
            long start = new DateTimeOffset(_Handler.StartedUtc).ToUnixTimeSeconds();
            StringBuilder sb = new StringBuilder("# Persistence\r\n");
            Line(sb, "loading", "0");
            Line(sb, "async_loading", "0");
            Line(sb, "rdb_changes_since_last_save", "0");
            Line(sb, "rdb_bgsave_in_progress", "0");
            Line(sb, "rdb_last_save_time", start.ToString(CultureInfo.InvariantCulture));
            Line(sb, "rdb_last_bgsave_status", "ok");
            Line(sb, "aof_enabled", "0");
            Line(sb, "aof_rewrite_in_progress", "0");
            Line(sb, "aof_last_write_status", "ok");
            Line(sb, "pepperx_persistence", durable ? "postgresql" : "disabled");
            Line(sb, "pepperx_structured_snapshots", durable ? "enabled" : "disabled");
            Line(sb, "pepperx_snapshot_delay_seconds", durable ? _Handler.Settings.Storage.StructuredSnapshotDelaySeconds.ToString(CultureInfo.InvariantCulture) : "0");
            return sb.ToString();
        }

        private string Stats()
        {
            RespCommandStatistics stats = _Handler.Statistics;
            MemoryStore? store = _Handler.Store;
            StringBuilder sb = new StringBuilder("# Stats\r\n");
            Line(sb, "total_connections_received", stats.ConnectionsReceived.ToString(CultureInfo.InvariantCulture));
            Line(sb, "total_commands_processed", stats.CommandsProcessed.ToString(CultureInfo.InvariantCulture));
            Line(sb, "instantaneous_ops_per_sec", "0");
            Line(sb, "total_net_input_bytes", stats.BytesIn.ToString(CultureInfo.InvariantCulture));
            Line(sb, "total_net_output_bytes", stats.BytesOut.ToString(CultureInfo.InvariantCulture));
            Line(sb, "rejected_connections", "0");
            Line(sb, "expired_subkeys", (store != null ? store.Statistics.ExpiredFields : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "expired_keys", (store != null ? store.Statistics.ExpiredKeys : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "evicted_keys", (store != null ? store.Statistics.EvictedKeys : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "evicted_clients", "0");
            Line(sb, "evicted_scripts", (_Handler.Scripts != null ? _Handler.Scripts.Cache.Evicted : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "keyspace_hits", (store != null ? store.Statistics.KeyspaceHits : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "keyspace_misses", (store != null ? store.Statistics.KeyspaceMisses : 0).ToString(CultureInfo.InvariantCulture));
            Line(sb, "pubsub_channels", _Handler.Broker.ChannelCount(false).ToString(CultureInfo.InvariantCulture));
            Line(sb, "pubsub_patterns", _Handler.Broker.PatternCount().ToString(CultureInfo.InvariantCulture));
            Line(sb, "pubsubshard_channels", _Handler.Broker.ChannelCount(true).ToString(CultureInfo.InvariantCulture));
            Line(sb, "total_error_replies", stats.ErrorReplies.ToString(CultureInfo.InvariantCulture));
            Line(sb, "pepperx_evicted_bytes", (store != null ? store.Statistics.EvictedBytes : 0).ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static string Replication()
        {
            StringBuilder sb = new StringBuilder("# Replication\r\n");
            Line(sb, "role", "master");
            Line(sb, "connected_slaves", "0");
            Line(sb, "master_failover_state", "no-failover");
            Line(sb, "master_replid", "0000000000000000000000000000000000000000");
            Line(sb, "master_replid2", "0000000000000000000000000000000000000000");
            Line(sb, "master_repl_offset", "0");
            Line(sb, "second_repl_offset", "-1");
            Line(sb, "repl_backlog_active", "0");
            Line(sb, "repl_backlog_size", "0");
            Line(sb, "repl_backlog_first_byte_offset", "0");
            Line(sb, "repl_backlog_histlen", "0");
            return sb.ToString();
        }

        private static string Cpu()
        {
            Process p = Process.GetCurrentProcess();
            StringBuilder sb = new StringBuilder("# CPU\r\n");
            Line(sb, "used_cpu_sys", p.PrivilegedProcessorTime.TotalSeconds.ToString("0.000000", CultureInfo.InvariantCulture));
            Line(sb, "used_cpu_user", p.UserProcessorTime.TotalSeconds.ToString("0.000000", CultureInfo.InvariantCulture));
            Line(sb, "used_cpu_sys_children", "0.000000");
            Line(sb, "used_cpu_user_children", "0.000000");
            return sb.ToString();
        }

        private string CommandStats()
        {
            StringBuilder sb = new StringBuilder("# Commandstats\r\n");
            foreach (KeyValuePair<string, long[]> e in _Handler.Statistics.SnapshotCommands())
            {
                long calls = e.Value[0];
                long usec = e.Value[1];
                double perCall = calls == 0 ? 0 : (double)usec / calls;
                sb.Append("cmdstat_").Append(e.Key).Append(":calls=").Append(calls.ToString(CultureInfo.InvariantCulture))
                    .Append(",usec=").Append(usec.ToString(CultureInfo.InvariantCulture))
                    .Append(",usec_per_call=").Append(perCall.ToString("0.00", CultureInfo.InvariantCulture))
                    .Append(",rejected_calls=").Append(e.Value[2].ToString(CultureInfo.InvariantCulture))
                    .Append(",failed_calls=").Append(e.Value[3].ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            }
            return sb.ToString();
        }

        private string ErrorStats()
        {
            StringBuilder sb = new StringBuilder("# Errorstats\r\n");
            foreach (KeyValuePair<string, long> e in _Handler.Statistics.SnapshotErrors())
            {
                sb.Append("errorstat_").Append(e.Key).Append(":count=").Append(e.Value.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            }
            return sb.ToString();
        }

        private async Task<string> KeyspaceAsync(CancellationToken token)
        {
            StringBuilder sb = new StringBuilder("# Keyspace\r\n");
            int databases = _Handler.Settings.Resp.DatabaseCount;
            for (int i = 0; i < databases; i++)
            {
                DataTypeContainer? container = await _Handler.ResolveDatabaseAsync(i, false, token).ConfigureAwait(false);
                if (container == null) continue;
                long keys;
                long expires = 0;
                long avgTtl = 0;
                long subExpiry = 0;
                MemoryStore? store = _Handler.Store;
                if (store != null)
                {
                    MemoryContainer? mc = store.GetContainer(container.Id);
                    if (mc == null) continue;
                    long now = store.Clock.UnixTimeMilliseconds;
                    long ttlSum = 0;
                    keys = 0;
                    foreach (MemoryEntry entry in mc.SnapshotEntries())
                    {
                        if (entry.Removed) continue;
                        keys++;
                        if (entry.ExpiresUtc.HasValue)
                        {
                            expires++;
                            ttlSum += Math.Max(0, entry.ExpiresAtMs - now);
                        }
                        if (entry.Value is MemoryHashValue hash && hash.FieldExpiryCount > 0) subExpiry++;
                        if (entry.Value is MemorySetValue members && members.MemberExpiryCount > 0) subExpiry++;
                    }
                    avgTtl = expires == 0 ? 0 : ttlSum / expires;
                }
                else
                {
                    keys = await _Handler.Database.Extents.CountActiveAsync(container.Id, token).ConfigureAwait(false);
                }
                if (keys == 0) continue;
                sb.Append("db").Append(i.ToString(CultureInfo.InvariantCulture))
                    .Append(":keys=").Append(keys.ToString(CultureInfo.InvariantCulture))
                    .Append(",expires=").Append(expires.ToString(CultureInfo.InvariantCulture))
                    .Append(",avg_ttl=").Append(avgTtl.ToString(CultureInfo.InvariantCulture))
                    .Append(",subexpiry=").Append(subExpiry.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            }
            return sb.ToString();
        }

        private static void Line(StringBuilder sb, string name, string value)
        {
            sb.Append(name).Append(':').Append(value).Append("\r\n");
        }

        #endregion
    }
}
