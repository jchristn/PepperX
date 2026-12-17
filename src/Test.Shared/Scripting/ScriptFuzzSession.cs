namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Host;
    using PepperX.Server.Api.Resp;
    using Test.Shared;

    /// <summary>
    /// One session of the script fuzzer: the scripts that <see cref="LuaScriptGenerator"/> makes from one seed, run one after the other on the same
    /// keys of the pinned Redis and of PepperX. Every reply is compared, and the state of all keys after every few scripts.
    /// </summary>
    internal sealed class ScriptFuzzSession
    {
        #region Internal-Members

        /// <summary>
        /// Scripts in one session.
        /// </summary>
        internal const int Scripts = 40;

        /// <summary>
        /// Scripts that ran.
        /// </summary>
        internal int Ran { get; private set; } = 0;

        /// <summary>
        /// Scripts that answered an error.
        /// </summary>
        internal int Errors { get; private set; } = 0;

        /// <summary>
        /// Scripts that the analysis lets run beside other commands.
        /// </summary>
        internal int Shared { get; private set; } = 0;

        #endregion

        #region Private-Members

        private const int _Database = 11;
        private const int _StateEvery = 5;

        // The value families of RespFuzzGenerator, with the read that shows a value of that family.
        private static readonly string[] _Families = new string[]
        {
            "str", "flt", "bit", "hll", "hash", "list", "set", "zset", "zlex", "geo", "stream", "json", "bf", "cf", "cms", "topk", "tdigest", "ts", "vset"
        };

        private static readonly ScriptHost _Host = new ScriptHost(new RespCommandTable(RespServerCommandNames.All, DataTypeCommandParser.Specs, null, RespServerCommandNames.Extensions), new TestScriptServer(), RespInfoBuilder.RedisVersion, Environment.ProcessorCount);

        private readonly int _Seed;
        private readonly bool _Declared;
        private readonly int _Protocol;
        private readonly string _Endpoint;
        private readonly string _Prefix;
        private readonly string _Label;
        private readonly List<string> _Keys = new List<string>();
        private readonly List<string> _History = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed. An odd seed uses RESP2, and an even one RESP3. One seed in three has scripts that use only the keys they declare.</param>
        /// <param name="endpoint">PepperX's host and port.</param>
        internal ScriptFuzzSession(int seed, string endpoint)
        {
            _Seed = seed;
            _Declared = seed % 3 == 0;
            _Protocol = (seed & 1) == 1 ? 2 : 3;
            _Endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
            _Label = "sf" + Guid.NewGuid().ToString("N").Substring(0, 10);
            _Prefix = _Label + ":";
            foreach (string family in _Families)
            {
                for (int slot = 0; slot < 3; slot++) _Keys.Add(_Prefix + family + slot.ToString(CultureInfo.InvariantCulture));
            }
            _Keys.Add(_Prefix + "nx0");
            _Keys.Add(_Prefix + "nx1");
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run the session up to the first difference.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The difference, or null.</returns>
        internal async Task<string?> RunAsync(CancellationToken token)
        {
            using RawResp redis = await OpenAsync(RedisReference.Endpoint, token).ConfigureAwait(false);
            using RawResp pepperx = await OpenAsync(_Endpoint, token).ConfigureAwait(false);
            LuaScriptGenerator generator = new LuaScriptGenerator(_Seed, _Prefix);
            SharedScriptGenerator declared = new SharedScriptGenerator(_Seed, _Prefix);
            try
            {
                for (int i = 0; i < Scripts; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string source = _Declared ? declared.Next() : generator.Next();
                    string how;
                    List<string[]> commands = _Declared ? Commands(source, declared.Keys, declared.Arguments, generator.Roll(100), out how)
                        : Commands(LuaScriptGenerator.Prelude + source, new List<string> { _Prefix }, new string[] { _Label }, generator.Roll(100), out how);
                    _History.Add(how + (_Declared ? " " + String.Join(" ", declared.Keys) : String.Empty) + ":\n" + source);
                    if (_Declared && _Host.Compile(Encoding.Latin1.GetBytes(source), new ScriptLimits(), token).Code.ExclusiveReason == null) Shared++;
                    string actual = await SendAsync(pepperx, commands).ConfigureAwait(false);
                    Ran++;
                    // Redis has no such limit: a value that doubles at every step takes all memory of its host.
                    if (actual.Contains("bytes of memory. script:", StringComparison.Ordinal)) return null;
                    string[] replies = new string[] { await SendAsync(redis, commands).ConfigureAwait(false), actual };
                    if (replies[0].Contains("\r\n-", StringComparison.Ordinal)) Errors++;
                    if (replies[0] != replies[1]) return Describe(i, "reply", replies[0], replies[1], 1);
                    if (i % _StateEvery != _StateEvery - 1) continue;
                    string[] states = await BothAsync(redis, pepperx, StateAsync, token).ConfigureAwait(false);
                    if (states[0] != states[1]) return Describe(i, "state", states[0], states[1], _StateEvery);
                }
                return null;
            }
            catch (System.IO.IOException e)
            {
                throw new InvalidOperationException("Seed " + _Seed + ", script " + _History.Count + ": " + e.Message + Environment.NewLine + _History.LastOrDefault(), e);
            }
            finally
            {
                try
                {
                    foreach (RawResp client in new RawResp[] { redis, pepperx })
                    {
                        await client.CommandAsync("FUNCTION", "DELETE", _Label).ConfigureAwait(false);
                        await client.CommandAsync(new string[] { "DEL" }.Concat(_Keys).ToArray()).ConfigureAwait(false);
                    }
                }
                catch (System.IO.IOException)
                {
                    // The exception that ended the session says more.
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<string[]> BothAsync(RawResp redis, RawResp pepperx, Func<RawResp, Task<string>> body, CancellationToken token)
        {
            Task<string> expected = Task.Run(() => body(redis), token);
            string actual = await body(pepperx).ConfigureAwait(false);
            return new string[] { await expected.ConfigureAwait(false), actual };
        }

        private static async Task<string> SendAsync(RawResp client, List<string[]> commands)
        {
            StringBuilder replies = new StringBuilder("\r\n");
            foreach (string[] command in commands) replies.Append(await client.CommandAsync(Bytes(command)).ConfigureAwait(false));
            return replies.ToString();
        }

        private static byte[][] Bytes(string[] command)
        {
            return command.Select(Encoding.Latin1.GetBytes).ToArray();
        }

        private static string[] Read(string type, string key)
        {
            switch (type)
            {
                case "string": return new string[] { "GET", key };
                case "hash": return new string[] { "HGETALL", key };
                case "list": return new string[] { "LRANGE", key, "0", "-1" };
                case "set": return new string[] { "SMEMBERS", key };
                case "zset": return new string[] { "ZRANGE", key, "0", "-1", "WITHSCORES" };
                case "stream": return new string[] { "XRANGE", key, "-", "+" };
                case "ReJSON-RL": return new string[] { "JSON.GET", key };
                case "MBbloom--": return new string[] { "BF.CARD", key };
                case "MBbloomCF": return new string[] { "CF.COUNT", key, "a" };
                case "CMSk-TYPE": return new string[] { "CMS.INFO", key };
                case "TopK-TYPE": return new string[] { "TOPK.LIST", key, "WITHCOUNT" };
                case "TDIS-TYPE": return new string[] { "TDIGEST.MAX", key };
                case "TSDB-TYPE": return new string[] { "TS.RANGE", key, "-", "+" };
                case "vectorset": return new string[] { "VCARD", key };
                default: return new string[] { "EXISTS", key };
            }
        }

        private static string Ordered(string type, string wire)
        {
            if (type != "hash" && type != "set") return wire;
            RespWireNode node = RespWireNode.Parse(wire);
            int group = type == "hash" ? 2 : 1;
            List<string> items = new List<string>();
            for (int i = 0; i + group <= node.Children.Count; i += group) items.Add(String.Concat(node.Children.Skip(i).Take(group).Select(c => c.Wire)));
            items.Sort(StringComparer.Ordinal);
            return String.Join(" ", items);
        }

        private async Task<string> StateAsync(RawResp client)
        {
            StringBuilder state = new StringBuilder();
            List<byte[][]> questions = new List<byte[][]>();
            foreach (string key in _Keys)
            {
                questions.Add(Bytes(new string[] { "TYPE", key }));
                questions.Add(Bytes(new string[] { "PTTL", key }));
            }
            await client.SendPipelineAsync(questions).ConfigureAwait(false);
            List<string> types = new List<string>();
            foreach (string key in _Keys)
            {
                types.Add(RespWireNode.Parse(await client.ReadAsync().ConfigureAwait(false)).Text);
                long left = Int64.Parse(RespWireNode.Parse(await client.ReadAsync().ConfigureAwait(false)).Text, CultureInfo.InvariantCulture);
                // Lifetimes are 1,000 seconds or more, and the two servers read their clocks at different times.
                types.Add(left < 0 ? left.ToString(CultureInfo.InvariantCulture) : "about " + ((left + 60000) / 200000));
            }
            questions.Clear();
            for (int i = 0; i < _Keys.Count; i++)
            {
                if (types[i * 2] != "none") questions.Add(Bytes(Read(types[i * 2], _Keys[i])));
            }
            if (questions.Count == 0) return String.Empty;
            await client.SendPipelineAsync(questions).ConfigureAwait(false);
            for (int i = 0; i < _Keys.Count; i++)
            {
                if (types[i * 2] == "none") continue;
                state.Append(_Keys[i].Substring(_Prefix.Length)).Append(' ').Append(types[i * 2]).Append(" ttl ").Append(types[(i * 2) + 1]).Append(' ').Append(Ordered(types[i * 2], await client.ReadAsync().ConfigureAwait(false))).Append('\n');
            }
            return state.ToString();
        }

        private async Task<RawResp> OpenAsync(string endpoint, CancellationToken token)
        {
            RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false);
            if (_Protocol == 3) await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
            await client.CommandAsync("SELECT", _Database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            return client;
        }

        private List<string[]> Commands(string text, List<string> keys, string[] arguments, int roll, out string how)
        {
            string[] rest = new string[] { keys.Count.ToString(CultureInfo.InvariantCulture) }.Concat(keys).Concat(arguments).ToArray();
            List<string[]> commands = new List<string[]>();
            if (roll < 6)
            {
                how = "EVAL_RO";
                commands.Add(new string[] { "EVAL_RO", text }.Concat(rest).ToArray());
            }
            else if (roll < 12)
            {
                how = "EVALSHA";
                commands.Add(new string[] { "SCRIPT", "LOAD", text });
                commands.Add(new string[] { "EVALSHA", System.Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.Latin1.GetBytes(text))) }.Concat(rest).ToArray());
            }
            else if (roll < 18)
            {
                how = "MULTI";
                commands.Add(new string[] { "MULTI" });
                commands.Add(new string[] { "EVAL", text }.Concat(rest).ToArray());
                commands.Add(new string[] { "INCR", _Prefix + "str0" });
                commands.Add(new string[] { "EXEC" });
            }
            else if (roll < 24)
            {
                how = "FCALL";
                commands.Add(new string[] { "FUNCTION", "LOAD", "REPLACE", "#!lua name=" + _Label + "\nredis.register_function('" + _Label + "', function(KEYS, ARGV) " + text + " end)" });
                commands.Add(new string[] { "FCALL", _Label }.Concat(rest).ToArray());
            }
            else
            {
                how = "EVAL";
                commands.Add(new string[] { "EVAL", text }.Concat(rest).ToArray());
            }
            return commands;
        }

        private string Describe(int index, string what, string expected, string actual, int scripts)
        {
            int at = 0;
            while (at < expected.Length && at < actual.Length && expected[at] == actual[at]) at++;
            at = Math.Max(0, at - 60);
            StringBuilder text = new StringBuilder();
            text.Append("seed ").Append(_Seed).Append(" RESP").Append(_Protocol).Append(" script ").Append(index + 1).Append(", ").Append(what).Append(" differs from character ").Append(at).AppendLine(":");
            text.Append("  Redis   ").AppendLine(Visible(expected, at)).Append("  PepperX ").AppendLine(Visible(actual, at));
            foreach (string script in _History.Skip(_History.Count - scripts)) text.AppendLine(Visible(script, 0).Replace("\\n", "\n", StringComparison.Ordinal));
            return text.ToString();
        }

        private static string Visible(string text, int from)
        {
            StringBuilder visible = new StringBuilder();
            foreach (char c in text.Skip(from).Take(from == 0 ? 6000 : 400))
            {
                if (c == '\n') visible.Append("\\n");
                else if (c < ' ' || c > '~') visible.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                else visible.Append(c);
            }
            return visible.ToString();
        }

        #endregion
    }
}
