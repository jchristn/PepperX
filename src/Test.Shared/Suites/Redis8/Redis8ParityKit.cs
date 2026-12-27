namespace Test.Shared.Suites.Redis8
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using Touchstone.Core;

    /// <summary>
    /// Shared building blocks of the Redis 8 type parity suites (T-RPS for JSON, the probabilistic types, time series,
    /// and vector sets; M11A-03, M11B-04, M11C-03, M11D-03): cases over several scripts, the command-table script
    /// (<c>COMMAND INFO</c>, <c>COMMAND DOCS</c>, arity errors in Redis's spelling), the keyspace script (<c>TYPE</c>,
    /// <c>OBJECT ENCODING</c>, <c>MEMORY USAGE</c>, <c>COPY</c>, <c>RENAME</c>, <c>DEL</c>, expiry, and
    /// <c>WRONGTYPE</c> in both directions), and a <c>SCAN ... TYPE</c> check against the reference Redis.
    /// </summary>
    internal static class Redis8ParityKit
    {
        #region Internal-Methods

        /// <summary>
        /// A parity case from script text.
        /// </summary>
        internal static TestCaseDescriptor Script(string suite, string id, string name, string text)
        {
            return RedisParityRunner.Case(suite, id, id + ": " + name, RedisScript.Parse(id, text));
        }

        /// <summary>
        /// A parity case over several scripts (each runs with its own key prefix).
        /// </summary>
        internal static TestCaseDescriptor Scripts(string suite, string id, string name, IEnumerable<RedisScript> scripts)
        {
            return RedisParityRunner.Case(suite, id, id + ": " + name, scripts.ToArray());
        }

        /// <summary>
        /// The command-table script for the commands of some families: <c>COMMAND INFO</c> and <c>COMMAND DOCS</c>
        /// of each command and all of them at once, each name sent alone in upper and lower case (the arity error
        /// names the command as Redis does: lower case for module commands, upper case for vector sets), and
        /// <c>COMMAND LIST FILTERBY MODULE</c> when a module is given.
        /// </summary>
        /// <param name="name">Script name.</param>
        /// <param name="module">Redis module name for <c>COMMAND LIST FILTERBY MODULE</c>, or null.</param>
        /// <param name="families">Families.</param>
        /// <returns>Script.</returns>
        internal static RedisScript CommandTable(string name, string? module, params DataTypeFamilyEnum[] families)
        {
            List<string> names = Names(families);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("COMMAND INFO " + String.Join(" ", names));
            foreach (string n in names)
            {
                sb.AppendLine("COMMAND INFO " + n);
                sb.AppendLine("COMMAND INFO " + n.ToUpperInvariant());
                sb.AppendLine("COMMAND DOCS " + n);
                DataTypeCommandSpec? spec;
                if (DataTypeCommandParser.TryGetSpec(n, out spec) && spec != null && Math.Abs(spec.Arity) >= 2)
                {
                    sb.AppendLine(n.ToUpperInvariant());
                    sb.AppendLine(n);
                }
            }
            if (module != null) sb.AppendLine("@unordered COMMAND LIST FILTERBY MODULE " + module);
            sb.AppendLine("@unordered COMMAND LIST FILTERBY PATTERN " + Pattern(names));
            return RedisScript.Parse(name, sb.ToString());
        }

        /// <summary>
        /// The keyspace script for one type: create it at <c>{p}a</c>, then <c>TYPE</c>, <c>OBJECT</c>,
        /// <c>MEMORY USAGE</c> (by type: sizes are per implementation), <c>EXISTS</c>, <c>COPY</c> (left out for the
        /// types Redis cannot copy, which PepperX copies: <see cref="KeyspaceCase"/> checks those), <c>RENAME</c>, <c>RENAMENX</c>, expiry through a write, <c>WRONGTYPE</c> both
        /// ways against a string, and <c>DEL</c>. Commands are templates with <c>{k}</c> for the key.
        /// </summary>
        /// <param name="name">Script name.</param>
        /// <param name="create">Commands that create the value.</param>
        /// <param name="read">Read commands.</param>
        /// <param name="write">Write commands that keep the value.</param>
        /// <param name="redisCopies">False for a type whose keys Redis refuses to copy.</param>
        /// <returns>Script.</returns>
        internal static RedisScript Keyspace(string name, string[] create, string[] read, string[] write, bool redisCopies = true)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string c in create) sb.AppendLine(At(c, "{p}a"));
            sb.AppendLine("TYPE {p}a");
            sb.AppendLine("OBJECT ENCODING {p}a");
            sb.AppendLine("OBJECT REFCOUNT {p}a");
            sb.AppendLine("OBJECT FREQ {p}a");
            sb.AppendLine("@type MEMORY USAGE {p}a");
            sb.AppendLine("MEMORY USAGE {p}missing");
            sb.AppendLine("EXISTS {p}a");
            sb.AppendLine("TOUCH {p}a {p}missing");
            sb.AppendLine("TYPE {p}missing");
            sb.AppendLine("OBJECT ENCODING {p}missing");
            foreach (string r in read) sb.AppendLine(At(r, "{p}a"));
            if (redisCopies) sb.AppendLine("COPY {p}a {p}b");
            sb.AppendLine("EXISTS {p}b");
            if (redisCopies) sb.AppendLine("COPY {p}a {p}a");
            sb.AppendLine("SET {p}d v");
            if (redisCopies)
            {
                sb.AppendLine("COPY {p}a {p}d");
                sb.AppendLine("COPY {p}a {p}d REPLACE");
            }

            sb.AppendLine("TYPE {p}d");
            sb.AppendLine("DEL {p}b {p}d");
            sb.AppendLine("RENAME {p}a {p}c");
            sb.AppendLine("EXISTS {p}a {p}c");
            sb.AppendLine("TYPE {p}c");
            foreach (string r in read) sb.AppendLine(At(r, "{p}c"));
            foreach (string c in create) sb.AppendLine(At(c, "{p}e"));
            sb.AppendLine("RENAMENX {p}c {p}e");
            sb.AppendLine("RENAMENX {p}c {p}f");
            sb.AppendLine("RENAME {p}f {p}e");
            sb.AppendLine("EXISTS {p}c {p}e {p}f");
            sb.AppendLine("EXPIRE {p}e 100");
            sb.AppendLine("@near=2 TTL {p}e");
            foreach (string w in write) sb.AppendLine(At(w, "{p}e"));
            sb.AppendLine("@near=2 TTL {p}e");
            sb.AppendLine("PERSIST {p}e");
            sb.AppendLine("TTL {p}e");
            sb.AppendLine("PEXPIRE {p}e 100000 NX");
            sb.AppendLine("@near=2000 PTTL {p}e");
            sb.AppendLine("EXPIRE {p}e 0");
            sb.AppendLine("EXISTS {p}e");
            sb.AppendLine("SET {p}s v");
            foreach (string r in read) sb.AppendLine(At(r, "{p}s"));
            foreach (string w in write) sb.AppendLine(At(w, "{p}s"));
            foreach (string c in create) sb.AppendLine(At(c, "{p}g"));
            sb.AppendLine("GET {p}g");
            sb.AppendLine("APPEND {p}g x");
            sb.AppendLine("LPUSH {p}g x");
            sb.AppendLine("HSET {p}g f v");
            sb.AppendLine("SET {p}g v");
            sb.AppendLine("TYPE {p}g");
            foreach (string c in create) sb.AppendLine(At(c, "{p}h"));
            sb.AppendLine("DEL {p}h {p}missing");
            sb.AppendLine("EXISTS {p}h");
            foreach (string r in read) sb.AppendLine(At(r, "{p}h"));
            foreach (string c in create) sb.AppendLine(At(c, "{p}u"));
            sb.AppendLine("UNLINK {p}u");
            sb.AppendLine("EXISTS {p}u");
            return RedisScript.Parse(name, sb.ToString());
        }

        /// <summary>
        /// A keyspace case: the keyspace script (<see cref="Keyspace"/>) against the reference Redis, then one value
        /// of every Redis 8 type (and a string, a hash, and a set) created under one prefix on the target and on the
        /// reference Redis, requiring <c>SCAN ... TYPE</c> to return the same keys for the given type names (as given,
        /// upper case, and lower case) and <c>TYPE</c> and <c>OBJECT ENCODING</c> to agree for every type.
        /// </summary>
        internal static TestCaseDescriptor KeyspaceCase(string suite, string id, string name, RedisScript keyspace, params string[] typeNames)
        {
            return RespFamilyCases.RespWithRedis(suite, id, name, async (px, redis, prefix, ct) =>
            {
                await RedisParityRunner.CheckAsync(keyspace, ct).ConfigureAwait(false);
                foreach (RawResp c in new RawResp[] { px, redis })
                {
                    foreach (string[] command in EveryType(prefix)) await c.CommandAsync(command).ConfigureAwait(false);
                }
                foreach (string typeName in typeNames)
                {
                    foreach (string spelled in new string[] { typeName, typeName.ToUpperInvariant(), typeName.ToLowerInvariant() })
                    {
                        string expected = String.Join(",", await ScanAsync(redis, prefix, spelled).ConfigureAwait(false));
                        string actual = String.Join(",", await ScanAsync(px, prefix, spelled).ConfigureAwait(false));
                        Check.Equal(expected, actual, "SCAN TYPE " + spelled);
                    }
                }
                foreach (string copied in new string[] { "bloom", "cuckoo", "cms", "topk", "tdigest", "vset" })
                {
                    // Redis refuses to copy these types and PepperX copies them (docs/RESP_COMPATIBILITY.md).
                    if (Array.IndexOf(typeNames, (await px.CommandAsync("TYPE", prefix + copied).ConfigureAwait(false)).TrimStart('+').TrimEnd()) < 0) continue;
                    Check.Equal("-ERR not supported for this module key\r\n", await redis.CommandAsync("COPY", prefix + copied, prefix + "copy").ConfigureAwait(false), "Redis COPY " + copied);
                    Check.Equal(":1\r\n", await px.CommandAsync("COPY", prefix + copied, prefix + "copy").ConfigureAwait(false), "COPY " + copied);
                    Check.Equal(await px.CommandAsync("TYPE", prefix + copied).ConfigureAwait(false), await px.CommandAsync("TYPE", prefix + "copy").ConfigureAwait(false), "TYPE of the copy");
                    Check.Equal(":0\r\n", await px.CommandAsync("COPY", prefix + copied, prefix + "copy").ConfigureAwait(false), "COPY over an existing key");
                    Check.Equal(":1\r\n", await px.CommandAsync("COPY", prefix + copied, prefix + "copy", "REPLACE").ConfigureAwait(false), "COPY REPLACE");
                    Check.Equal(":1\r\n", await px.CommandAsync("DEL", prefix + "copy").ConfigureAwait(false), "DEL of the copy");
                }
                string all = String.Join(",", await ScanAsync(redis, prefix, null).ConfigureAwait(false));
                Check.Equal(all, String.Join(",", await ScanAsync(px, prefix, null).ConfigureAwait(false)), "SCAN without TYPE");
                foreach (string[] command in EveryType(prefix))
                {
                    Check.Equal(await redis.CommandAsync("TYPE", command[1]).ConfigureAwait(false), await px.CommandAsync("TYPE", command[1]).ConfigureAwait(false), "TYPE " + command[1]);
                    Check.Equal(await redis.CommandAsync("OBJECT", "ENCODING", command[1]).ConfigureAwait(false), await px.CommandAsync("OBJECT", "ENCODING", command[1]).ConfigureAwait(false), "OBJECT ENCODING " + command[1]);
                }
            });
        }

        #endregion

        #region Private-Methods

        private static List<string[]> EveryType(string prefix)
        {
            return new List<string[]>
            {
                new string[] { "SET", prefix + "str", "v" },
                new string[] { "HSET", prefix + "hash", "f", "v" },
                new string[] { "SADD", prefix + "set", "m" },
                new string[] { "JSON.SET", prefix + "json", "$", "{\"a\":1}" },
                new string[] { "BF.ADD", prefix + "bloom", "x" },
                new string[] { "CF.ADD", prefix + "cuckoo", "x" },
                new string[] { "CMS.INITBYDIM", prefix + "cms", "10", "2" },
                new string[] { "TOPK.RESERVE", prefix + "topk", "3" },
                new string[] { "TDIGEST.CREATE", prefix + "tdigest" },
                new string[] { "TS.CREATE", prefix + "ts" },
                new string[] { "VADD", prefix + "vset", "VALUES", "2", "1", "0", "e" }
            };
        }

        private static async Task<List<string>> ScanAsync(RawResp client, string prefix, string? type)
        {
            List<string> keys = new List<string>();
            string cursor = "0";
            int rounds = 0;
            do
            {
                List<string> args = new List<string> { "SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000" };
                if (type != null)
                {
                    args.Add("TYPE");
                    args.Add(type);
                }
                List<string> items = RespFamilyCases.Bulks(await client.CommandAsync(args.ToArray()).ConfigureAwait(false));
                if (items.Count == 0) break;
                cursor = items[0];
                for (int i = 1; i < items.Count; i++) keys.Add(items[i]);
                rounds++;
            }
            while (cursor != "0" && rounds < 100000);
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        private static List<string> Names(DataTypeFamilyEnum[] families)
        {
            List<string> names = new List<string>();
            foreach (DataTypeCommandSpec spec in DataTypeCommandParser.Specs)
            {
                if (Array.IndexOf(families, spec.Family) < 0) continue;
                if (spec.IsBlocking) continue;
                string lower = spec.Name.ToLowerInvariant();
                if (!RespCommandTable.RedisHasCommand(lower)) continue;
                if (!names.Contains(lower)) names.Add(lower);
            }
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        private static string Pattern(List<string> names)
        {
            // The common prefix of the names plus a star (json.*, v*), so the listing is limited to the family.
            string common = names.Count == 0 ? String.Empty : names[0];
            foreach (string n in names)
            {
                int i = 0;
                while (i < common.Length && i < n.Length && common[i] == n[i]) i++;
                common = common.Substring(0, i);
            }
            return common + "*";
        }

        private static string At(string template, string key)
        {
            return template.Replace("{k}", key, StringComparison.Ordinal);
        }

        #endregion
    }
}
