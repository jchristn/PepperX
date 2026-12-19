namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Warden's own answers to node-wide RESP commands for tenant callers (D16): <c>INFO</c> with the
    /// <c>server</c>, <c>clients</c>, <c>replication</c>, <c>modules</c>, <c>cluster</c>, and <c>keyspace</c> sections
    /// describing only the caller's connection, <c>CONFIG GET</c> over a short list of harmless parameters, and
    /// <c>CLIENT INFO</c> and <c>CLIENT LIST</c> showing only the caller's connection. Nothing here names a node, a
    /// backend container, another tenant, or another connection. Many client libraries send <c>INFO</c> and
    /// <c>CONFIG GET</c> while connecting, so these answers keep them working. Stateless and thread-safe.
    /// </summary>
    public static class RespTenantReplies
    {
        /// <summary>
        /// The Redis version reported, the same pinned parity baseline PepperX reports.
        /// </summary>
        public const string RedisVersion = "8.12.1";

        private static readonly string[] _Sections = new string[] { "server", "clients", "replication", "modules", "cluster", "keyspace" };
        private static readonly DateTime _StartedUtc = DateTime.UtcNow;

        /// <summary>
        /// <c>INFO [section ...]</c>. Sections a tenant may not see (memory, stats, persistence, cpu, commandstats,
        /// errorstats) are left out, as Redis leaves out unknown sections.
        /// </summary>
        /// <param name="sections">Requested section names, any case; empty for the default set.</param>
        /// <param name="facts">The caller's connection.</param>
        /// <param name="tcpPort">Warden's RESP listener port.</param>
        /// <returns>The INFO text.</returns>
        public static string Info(IReadOnlyList<string> sections, RespConnectionFacts facts, int tcpPort)
        {
            ArgumentNullException.ThrowIfNull(sections);
            ArgumentNullException.ThrowIfNull(facts);
            HashSet<string> wanted = new HashSet<string>(StringComparer.Ordinal);
            if (sections.Count == 0)
            {
                foreach (string s in _Sections) wanted.Add(s);
            }
            else
            {
                foreach (string raw in sections)
                {
                    string s = raw.ToLowerInvariant();
                    if (s == "all" || s == "everything" || s == "default")
                    {
                        foreach (string each in _Sections) wanted.Add(each);
                    }
                    else
                    {
                        wanted.Add(s);
                    }
                }
            }

            StringBuilder sb = new StringBuilder();
            foreach (string section in _Sections)
            {
                if (!wanted.Contains(section)) continue;
                if (sb.Length > 0) sb.Append("\r\n");
                sb.Append(Section(section, facts, tcpPort));
            }

            return sb.ToString();
        }

        /// <summary>
        /// <c>CONFIG GET pattern [pattern ...]</c> over the parameters a tenant may read: <c>databases</c> (the tenant's
        /// database count), <c>replica-read-only</c> and <c>slave-read-only</c> (<c>yes</c>), and <c>timeout</c>
        /// (<c>0</c>). Patterns use Redis glob rules and match case-insensitively.
        /// </summary>
        /// <param name="patterns">Patterns.</param>
        /// <param name="databases">The tenant's database count.</param>
        /// <returns>Matching parameter names and values, in a fixed order. Never null.</returns>
        public static List<KeyValuePair<string, string>> ConfigGet(IReadOnlyList<string> patterns, int databases)
        {
            ArgumentNullException.ThrowIfNull(patterns);
            List<KeyValuePair<string, string>> all = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("databases", databases.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("replica-read-only", "yes"),
                new KeyValuePair<string, string>("slave-read-only", "yes"),
                new KeyValuePair<string, string>("timeout", "0")
            };

            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> entry in all)
            {
                foreach (string pattern in patterns)
                {
                    if (Glob(pattern.ToLowerInvariant(), 0, entry.Key, 0))
                    {
                        result.Add(entry);
                        break;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// One <c>CLIENT INFO</c> or <c>CLIENT LIST</c> line for the caller's connection, ending with a line feed, with
        /// Redis's field order. A container selected by name adds <c>container=&lt;frontend name&gt;</c> after <c>db</c>.
        /// </summary>
        /// <param name="facts">The caller's connection.</param>
        /// <returns>The line.</returns>
        public static string ClientLine(RespConnectionFacts facts)
        {
            ArgumentNullException.ThrowIfNull(facts);
            DateTime now = DateTime.UtcNow;
            long age = (long)Math.Max(0, (now - facts.ConnectedUtc).TotalSeconds);
            long idle = (long)Math.Max(0, (now - facts.LastCommandUtc).TotalSeconds);
            string flags = String.Empty;
            if (facts.Subscriptions + facts.PatternSubscriptions + facts.ShardSubscriptions > 0) flags += "P";
            if (facts.InMulti) flags += "x";
            if (flags.Length == 0) flags = "N";

            StringBuilder sb = new StringBuilder();
            sb.Append("id=").Append(facts.Id.ToString(CultureInfo.InvariantCulture));
            sb.Append(" addr=").Append(Word(facts.Address));
            sb.Append(" laddr=").Append(Word(facts.LocalAddress));
            sb.Append(" fd=0");
            sb.Append(" name=").Append(Word(facts.Name));
            sb.Append(" age=").Append(age.ToString(CultureInfo.InvariantCulture));
            sb.Append(" idle=").Append(idle.ToString(CultureInfo.InvariantCulture));
            sb.Append(" flags=").Append(flags);
            sb.Append(" db=").Append(Math.Max(0, facts.Database).ToString(CultureInfo.InvariantCulture));
            if (facts.Container != null) sb.Append(" container=").Append(Word(facts.Container));
            sb.Append(" sub=").Append(facts.Subscriptions.ToString(CultureInfo.InvariantCulture));
            sb.Append(" psub=").Append(facts.PatternSubscriptions.ToString(CultureInfo.InvariantCulture));
            sb.Append(" ssub=").Append(facts.ShardSubscriptions.ToString(CultureInfo.InvariantCulture));
            sb.Append(" multi=").Append(facts.InMulti ? "0" : "-1");
            sb.Append(" watch=0");
            sb.Append(" qbuf=0 qbuf-free=0 argv-mem=0 multi-mem=0 rbs=0 rbp=0 obl=0 oll=0 omem=0 omem-shared=0 omem-unshared=0 tot-mem=0 events=r");
            sb.Append(" cmd=").Append(Word(facts.LastCommand));
            sb.Append(" user=").Append(Word(facts.User));
            sb.Append(" redir=-1");
            sb.Append(" resp=").Append(facts.Protocol.ToString(CultureInfo.InvariantCulture));
            sb.Append(" lib-name=").Append(Word(facts.LibraryName));
            sb.Append(" lib-ver=").Append(Word(facts.LibraryVersion));
            sb.Append(" io-thread=0");
            sb.Append(" tot-cmds=").Append(facts.Commands.ToString(CultureInfo.InvariantCulture));
            sb.Append('\n');
            return sb.ToString();
        }

        /// <summary>
        /// Redis glob matching (<c>*</c>, <c>?</c>, <c>[...]</c> with ranges and <c>^</c>, and <c>\</c> escapes).
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <param name="p">Position in the pattern.</param>
        /// <param name="text">Text.</param>
        /// <param name="t">Position in the text.</param>
        /// <returns>True when the pattern matches the whole text.</returns>
        public static bool Glob(string pattern, int p, string text, int t)
        {
            ArgumentNullException.ThrowIfNull(pattern);
            ArgumentNullException.ThrowIfNull(text);
            while (p < pattern.Length)
            {
                char c = pattern[p];
                if (c == '*')
                {
                    while (p + 1 < pattern.Length && pattern[p + 1] == '*') p++;
                    if (p + 1 == pattern.Length) return true;
                    for (int i = t; i <= text.Length; i++)
                    {
                        if (Glob(pattern, p + 1, text, i)) return true;
                    }

                    return false;
                }

                if (t >= text.Length) return false;
                if (c == '?')
                {
                    p++;
                    t++;
                    continue;
                }

                if (c == '[')
                {
                    int q = p + 1;
                    bool negate = q < pattern.Length && pattern[q] == '^';
                    if (negate) q++;
                    bool match = false;
                    while (q < pattern.Length && pattern[q] != ']')
                    {
                        if (pattern[q] == '\\' && q + 1 < pattern.Length)
                        {
                            q++;
                            if (pattern[q] == text[t]) match = true;
                        }
                        else if (q + 2 < pattern.Length && pattern[q + 1] == '-' && pattern[q + 2] != ']')
                        {
                            char lo = pattern[q];
                            char hi = pattern[q + 2];
                            if (lo > hi)
                            {
                                char swap = lo;
                                lo = hi;
                                hi = swap;
                            }

                            if (text[t] >= lo && text[t] <= hi) match = true;
                            q += 2;
                        }
                        else if (pattern[q] == text[t])
                        {
                            match = true;
                        }

                        q++;
                    }

                    if (negate) match = !match;
                    if (!match) return false;
                    p = q < pattern.Length ? q + 1 : q;
                    t++;
                    continue;
                }

                if (c == '\\' && p + 1 < pattern.Length)
                {
                    p++;
                    c = pattern[p];
                }

                if (c != text[t]) return false;
                p++;
                t++;
            }

            return t == text.Length;
        }

        private static string Section(string section, RespConnectionFacts facts, int tcpPort)
        {
            StringBuilder sb = new StringBuilder();
            switch (section)
            {
                case "server":
                    DateTime now = DateTime.UtcNow;
                    long uptime = (long)(now - _StartedUtc).TotalSeconds;
                    long micros = (now.Ticks - DateTime.UnixEpoch.Ticks) / 10;
                    sb.Append("# Server\r\n");
                    Line(sb, "redis_version", RedisVersion);
                    Line(sb, "redis_git_sha1", "00000000");
                    Line(sb, "redis_git_dirty", "0");
                    Line(sb, "redis_build_id", "0");
                    Line(sb, "redis_mode", "standalone");

                    // Redisson takes a server without this line for Windows and then misreads the messages of its scripts.
                    Line(sb, "os", "PepperX.Warden");
                    Line(sb, "arch_bits", "64");
                    Line(sb, "multiplexing_api", "dotnet");
                    Line(sb, "tcp_port", tcpPort.ToString(CultureInfo.InvariantCulture));
                    Line(sb, "server_time_usec", micros.ToString(CultureInfo.InvariantCulture));
                    Line(sb, "uptime_in_seconds", uptime.ToString(CultureInfo.InvariantCulture));
                    Line(sb, "uptime_in_days", (uptime / 86400).ToString(CultureInfo.InvariantCulture));
                    Line(sb, "hz", "10");
                    Line(sb, "configured_hz", "10");
                    Line(sb, "pepperx_version", PepperX.Warden.Core.Constants.ProductVersion);
                    Line(sb, "pepperx_warden", "1");
                    break;
                case "clients":
                    bool pubsub = facts.Subscriptions + facts.PatternSubscriptions + facts.ShardSubscriptions > 0;
                    sb.Append("# Clients\r\n");
                    Line(sb, "connected_clients", "1");
                    Line(sb, "cluster_connections", "0");
                    Line(sb, "maxclients", "10000");
                    Line(sb, "client_recent_max_input_buffer", "0");
                    Line(sb, "client_recent_max_output_buffer", "0");
                    Line(sb, "blocked_clients", "0");
                    Line(sb, "tracking_clients", "0");
                    Line(sb, "pubsub_clients", pubsub ? "1" : "0");
                    Line(sb, "watching_clients", "0");
                    Line(sb, "clients_in_timeout_table", "0");
                    Line(sb, "total_watched_keys", "0");
                    Line(sb, "total_blocking_keys", "0");
                    Line(sb, "total_blocking_keys_on_nokey", "0");
                    break;
                case "replication":
                    sb.Append("# Replication\r\n");
                    Line(sb, "role", "master");
                    Line(sb, "connected_slaves", "0");
                    break;
                case "modules":
                    sb.Append("# Modules\r\n");
                    break;
                case "cluster":
                    sb.Append("# Cluster\r\n");
                    Line(sb, "cluster_enabled", "0");
                    break;
                default:
                    sb.Append("# Keyspace\r\n");
                    break;
            }

            return sb.ToString();
        }

        private static void Line(StringBuilder sb, string name, string value)
        {
            sb.Append(name).Append(':').Append(value).Append("\r\n");
        }

        private static string Word(string? value)
        {
            if (String.IsNullOrEmpty(value)) return String.Empty;
            StringBuilder sb = new StringBuilder(value.Length);
            foreach (char c in value) sb.Append(c <= ' ' || c == 127 ? '_' : c);
            return sb.ToString();
        }
    }
}
