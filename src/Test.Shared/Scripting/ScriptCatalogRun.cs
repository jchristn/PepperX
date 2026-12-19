namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Shared;

    /// <summary>
    /// Runs the lines of parity scripts twice on each server, sent directly under one key prefix and called from a script under another,
    /// and compares the replies: the script's with the direct one after the conversions, and PepperX's with Redis's.
    /// </summary>
    internal sealed class ScriptCatalogRun
    {
        #region Internal-Members

        /// <summary>
        /// Differences found.
        /// </summary>
        internal List<string> Failures { get; } = new List<string>();

        /// <summary>
        /// Commands that a script called without getting an error.
        /// </summary>
        internal HashSet<string> Succeeded { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Lines whose script reply was compared with the direct reply.
        /// </summary>
        internal long Compared { get; private set; } = 0;

        /// <summary>
        /// Lines whose script reply was compared with Redis's.
        /// </summary>
        internal long ComparedWithRedis { get; private set; } = 0;

        #endregion

        #region Private-Members

        private static readonly byte[] _Eval = Encoding.ASCII.GetBytes("EVAL");
        private static readonly byte[] _Zero = Encoding.ASCII.GetBytes("0");
        private static readonly byte[] _Resp2 = Encoding.ASCII.GetBytes("return redis.pcall(unpack(ARGV))");
        private static readonly byte[] _Resp3 = Encoding.ASCII.GetBytes("redis.setresp(3) return redis.pcall(unpack(ARGV))");

        private readonly CommandCatalog _Catalog;
        private readonly HashSet<string> _Left;
        private readonly string _Endpoint;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="catalog">PepperX's catalog.</param>
        /// <param name="left">Parity scripts with one of these commands are left out.</param>
        /// <param name="endpoint">PepperX's host and port.</param>
        internal ScriptCatalogRun(CommandCatalog catalog, HashSet<string> left, string endpoint)
        {
            _Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _Left = left ?? throw new ArgumentNullException(nameof(left));
            _Endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A script that runs one command line and returns its reply.
        /// </summary>
        /// <param name="line">Command and arguments.</param>
        /// <param name="protocol">2 or 3.</param>
        /// <returns>The <c>EVAL</c> command.</returns>
        internal static byte[][] Script(byte[][] line, int protocol)
        {
            ArgumentNullException.ThrowIfNull(line);
            return new byte[][] { _Eval, protocol == 3 ? _Resp3 : _Resp2, _Zero }.Concat(line).ToArray();
        }

        /// <summary>
        /// Run one parity script under both protocols.
        /// </summary>
        /// <param name="script">Script.</param>
        /// <param name="whole">True to run it although it has commands of the list given to the constructor.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task CompareAsync(RedisScript script, bool whole, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(script);
            // The empty key cannot have a prefix, so the two runs would meet in it.
            if (script.EmptyKey || script.Steps.Any(s => s.Args.Count > 1 && s.Args[1].Length == 0) || (!whole && script.Steps.Any(s => _Left.Contains(Encoding.Latin1.GetString(s.Args[0]).ToLowerInvariant())))) return;
            for (int protocol = 2; protocol <= 3; protocol++) await CompareAsync(script, protocol, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static async Task<RawResp> OpenAsync(string endpoint, RedisScript script, int protocol, CancellationToken token)
        {
            RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false);
            client.ResetOnClose();
            if (protocol == 3) await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
            await client.CommandAsync("SELECT", (script.Database ?? RedisParityRunner.Database).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            return client;
        }

        private static bool Same(RedisScriptStep step, string name, string expected, string actual)
        {
            expected = ScriptReplyConversion.Sort(expected);
            actual = ScriptReplyConversion.Sort(actual);
            if (RedisParityRunner.Matches(step, expected, actual)) return true;
            // These replies hold the milliseconds since an entry was delivered.
            return (name == "xpending" || name.StartsWith("xinfo|", StringComparison.Ordinal)) && Near(RespWireNode.Parse(expected), RespWireNode.Parse(actual));
        }

        private static bool Near(RespWireNode expected, RespWireNode actual)
        {
            if (expected.Wire == actual.Wire) return true;
            if (expected.Type != actual.Type || expected.Children.Count != actual.Children.Count) return false;
            if (expected.Type == ':') return Math.Abs(Int64.Parse(expected.Text, CultureInfo.InvariantCulture) - Int64.Parse(actual.Text, CultureInfo.InvariantCulture)) < 5000;
            for (int i = 0; i < expected.Children.Count; i++)
            {
                if (!Near(expected.Children[i], actual.Children[i])) return false;
            }
            return expected.IsAggregate;
        }

        private async Task<string> DirectAsync(RawResp client, string? name, byte[][] line)
        {
            // TS.READ can wait too, and has no such flag in Redis.
            bool waits = name != null && (_Catalog.IsBlocking(name) || line.Any(a => Encoding.Latin1.GetString(a).Equals("BLOCK", StringComparison.OrdinalIgnoreCase)));
            if (!waits) return await client.CommandAsync(line).ConfigureAwait(false);
            // In a transaction a blocking command does not wait, as in a script.
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            string queued = await client.CommandAsync(line).ConfigureAwait(false);
            RespWireNode replies = RespWireNode.Parse(await client.CommandAsync("EXEC").ConfigureAwait(false));
            return replies.Children.Count == 1 ? replies.Children[0].Wire : queued;
        }

        private async Task CompareAsync(RedisScript script, int protocol, CancellationToken token)
        {
            string id = Guid.NewGuid().ToString("N").Substring(0, 10);
            string direct = "sd" + id + ":";
            string scripted = "ss" + id + ":";
            try
            {
                using RawResp redisDirect = await OpenAsync(RedisReference.Endpoint, script, protocol, token).ConfigureAwait(false);
                using RawResp redisScripted = await OpenAsync(RedisReference.Endpoint, script, protocol, token).ConfigureAwait(false);
                using RawResp pepperxDirect = await OpenAsync(_Endpoint, script, protocol, token).ConfigureAwait(false);
                using RawResp pepperxScripted = await OpenAsync(_Endpoint, script, protocol, token).ConfigureAwait(false);
                foreach (RedisScriptStep step in script.Steps)
                {
                    token.ThrowIfCancellationRequested();
                    if (step.OnlyProtocol != 0 && step.OnlyProtocol != protocol) continue;
                    byte[][] plain = step.Resolve(direct);
                    byte[][] called = step.Resolve(scripted);
                    string? name = _Catalog.NameOf(plain);
                    bool comparable = name != null && name != "select" && !_Catalog.IsRefused(name);
                    if (comparable) called = Script(called, protocol);
                    Task<string[]> redis = Task.Run(async () => new string[] { await DirectAsync(redisDirect, name, plain).ConfigureAwait(false), await redisScripted.CommandAsync(called).ConfigureAwait(false) }, token);
                    string directReply = (await DirectAsync(pepperxDirect, name, plain).ConfigureAwait(false)).Replace(direct, scripted, StringComparison.Ordinal);
                    string scriptReply = await pepperxScripted.CommandAsync(called).ConfigureAwait(false);
                    string[] reference = await redis.ConfigureAwait(false);
                    if (!comparable) continue;

                    // Durable mode refuses commands that change an index in a script, because a script that stops could not undo them.
                    // The command runs on its own instead, so that the lines after it find the index.
                    if (TestTarget.Current != TestTargetEnum.Memory && scriptReply.Contains(" is not allowed in a script or MULTI in Durable mode", StringComparison.Ordinal))
                    {
                        Check.True(name!.StartsWith("ft.", StringComparison.Ordinal), name + " refused in a script");
                        await pepperxScripted.CommandAsync(step.Resolve(scripted)).ConfigureAwait(false);
                        Succeeded.Add(name!);
                        continue;
                    }

                    string where = script.Name + " RESP" + protocol + " [" + step.Line + "]: ";
                    if (!directReply.StartsWith("-ERR wrong number of arguments", StringComparison.Ordinal))
                    {
                        Compared++;
                        string expected = ScriptReplyConversion.Convert(directReply, protocol);
                        if (!Same(step, name!, expected, scriptReply))
                        {
                            Failures.Add(where + "direct " + RedisParityRunner.Escape(expected) + " script " + RedisParityRunner.Escape(scriptReply) + " Redis script " + RedisParityRunner.Escape(reference[1]));
                            return;
                        }
                    }
                    if (!scriptReply.StartsWith('-')) Succeeded.Add(name!);

                    // Where the direct replies differ, other suites say why.
                    if (!RedisParityRunner.Matches(step, reference[0].Replace(direct, scripted, StringComparison.Ordinal), directReply)) continue;
                    ComparedWithRedis++;
                    if (Same(step, name!, reference[1], scriptReply)) continue;
                    Failures.Add(where + "Redis script " + RedisParityRunner.Escape(reference[1]) + " PepperX script " + RedisParityRunner.Escape(scriptReply));
                    return;
                }
            }
            finally
            {
                foreach (string prefix in new string[] { direct, scripted })
                {
                    await RedisParityRunner.CleanAsync(RedisReference.Endpoint, prefix, script.Database, token).ConfigureAwait(false);
                    await RedisParityRunner.CleanAsync(_Endpoint, prefix, script.Database, token).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
