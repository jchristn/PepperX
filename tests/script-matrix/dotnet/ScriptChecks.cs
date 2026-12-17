namespace ScriptMatrix
{
    using System;
    using System.Linq;
    using System.Net;
    using System.Threading.Tasks;
    using StackExchange.Redis;

    /// <summary>
    /// <c>ScriptEvaluate</c>, <c>LuaScript</c>, <c>LoadedLuaScript</c>, and the scripts StackExchange.Redis uses itself.
    /// </summary>
    public sealed class ScriptChecks
    {
        private readonly ConnectionMultiplexer _First;
        private readonly ConnectionMultiplexer _Second;
        private readonly string _Prefix = "se" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";

        /// <summary>
        /// Checks on two connections.
        /// </summary>
        /// <param name="first">First connection.</param>
        /// <param name="second">Second connection, to the other node when there is one.</param>
        public ScriptChecks(ConnectionMultiplexer first, ConnectionMultiplexer second)
        {
            _First = first ?? throw new ArgumentNullException(nameof(first));
            _Second = second ?? throw new ArgumentNullException(nameof(second));
        }

        /// <summary>
        /// Run the checks.
        /// </summary>
        /// <param name="runner">Runner.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(CheckRunner runner)
        {
            await runner.RunAsync("StackExchange.Redis: ScriptEvaluate, reply types, and errors", EvaluateAsync).ConfigureAwait(false);
            await runner.RunAsync("StackExchange.Redis: LuaScript with named parameters", PreparedAsync).ConfigureAwait(false);
            await runner.RunAsync("StackExchange.Redis: LoadedLuaScript and SCRIPT FLUSH", LoadedAsync).ConfigureAwait(false);
            await runner.RunAsync("StackExchange.Redis: scripts in a transaction and in a batch", TransactionAsync).ConfigureAwait(false);
            await runner.RunAsync("StackExchange.Redis: LockTake, LockExtend, LockRelease", LockAsync).ConfigureAwait(false);
            await runner.RunAsync("StackExchange.Redis: 400 concurrent scripts on two connections", ConcurrentAsync).ConfigureAwait(false);
        }

        private async Task EvaluateAsync()
        {
            IDatabase a = _First.GetDatabase();
            IDatabase b = _Second.GetDatabase();
            RedisKey key = _Prefix + "n";
            RedisResult sum = await a.ScriptEvaluateAsync("return redis.call('INCRBY', KEYS[1], ARGV[1])", new RedisKey[] { key }, new RedisValue[] { 7 }).ConfigureAwait(false);
            CheckRunner.Same(7, (int)sum, "INCRBY");
            RedisResult read = await b.ScriptEvaluateReadOnlyAsync("return redis.call('GET', KEYS[1])", new RedisKey[] { key }).ConfigureAwait(false);
            CheckRunner.Same("7", (string?)read, "EVAL_RO on the other connection");

            RedisResult[] items = (RedisResult[])(await b.ScriptEvaluateAsync("return {1, 'two', {3, 4}, false, 5.9, true}").ConfigureAwait(false))!;
            CheckRunner.Same("1|two|3,4||5|1", String.Join("|", items.Select(i => i.Resp2Type == ResultType.Array && !i.IsNull ? String.Join(",", (string[])i!) : (string?)i)), "a nested reply");

            byte[] binary = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            CheckRunner.Same(Convert.ToHexString(binary), Convert.ToHexString((byte[])(await a.ScriptEvaluateAsync("return ARGV[1]", null, new RedisValue[] { binary }).ConfigureAwait(false))!), "binary data");

            try
            {
                await a.ScriptEvaluateAsync("return redis.error_reply('CUSTOM refused')").ConfigureAwait(false);
            }
            catch (RedisServerException e)
            {
                CheckRunner.Same(true, e.Message.StartsWith("CUSTOM refused", StringComparison.Ordinal), "the error text (" + e.Message + ")");
                await a.KeyDeleteAsync(key).ConfigureAwait(false);
                return;
            }
            throw new InvalidOperationException("an error reply raises an exception");
        }

        private async Task PreparedAsync()
        {
            LuaScript script = LuaScript.Prepare("redis.call('SET', @key, @value) return redis.call('GET', @key) .. @suffix");
            RedisKey key = _Prefix + "named";
            foreach (ConnectionMultiplexer connection in new ConnectionMultiplexer[] { _First, _Second })
            {
                RedisResult result = await connection.GetDatabase().ScriptEvaluateAsync(script, new { key = key, value = "v", suffix = 12 }).ConfigureAwait(false);
                CheckRunner.Same("v12", (string?)result, "named parameters");
            }
            await _First.GetDatabase().KeyDeleteAsync(key).ConfigureAwait(false);
        }

        private async Task LoadedAsync()
        {
            IServer server = Server(_First);
            LoadedLuaScript loaded = await LuaScript.Prepare("return redis.call('INCRBY', @key, @by)").LoadAsync(server).ConfigureAwait(false);
            RedisKey key = _Prefix + "loaded";
            CheckRunner.Same(3, (int)await loaded.EvaluateAsync(_Second.GetDatabase(), new { key = key, by = 3 }).ConfigureAwait(false), "EVALSHA on the other connection");
            CheckRunner.Same(true, await Server(_Second).ScriptExistsAsync(loaded.Hash).ConfigureAwait(false), "SCRIPT EXISTS");

            await server.ScriptFlushAsync().ConfigureAwait(false);
            CheckRunner.Same(false, await server.ScriptExistsAsync(loaded.Hash).ConfigureAwait(false), "gone after SCRIPT FLUSH");

            // The library still believes that the script is loaded, so this is EVALSHA, NOSCRIPT, and then EVAL.
            IDatabase a = _First.GetDatabase();
            RedisResult again = await a.ScriptEvaluateAsync(LuaScript.Prepare("return redis.call('INCRBY', @key, @by)"), new { key = key, by = 3 }).ConfigureAwait(false);
            CheckRunner.Same(6, (int)again, "after the flush");
            await a.KeyDeleteAsync(key).ConfigureAwait(false);
        }

        private async Task TransactionAsync()
        {
            RedisKey key = _Prefix + "tx";
            RedisKey[] keys = new RedisKey[] { key };
            const string Script = "return redis.call('INCR', KEYS[1]) + 0 * 1";
            IDatabase a = _First.GetDatabase();
            ITransaction transaction = a.CreateTransaction();
            transaction.AddCondition(Condition.KeyNotExists(key));
            Task<RedisResult> one = transaction.ScriptEvaluateAsync(Script, keys);
            Task<RedisResult> two = transaction.ScriptEvaluateAsync(Script, keys);
            CheckRunner.Same(true, await transaction.ExecuteAsync().ConfigureAwait(false), "EXEC");
            CheckRunner.Same("1,2", (int)await one.ConfigureAwait(false) + "," + (int)await two.ConfigureAwait(false), "replies in EXEC");

            IBatch batch = _Second.GetDatabase().CreateBatch();
            Task<RedisResult>[] tasks = Enumerable.Range(0, 50).Select(i => batch.ScriptEvaluateAsync(Script, keys)).ToArray();
            batch.Execute();
            RedisResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            CheckRunner.Same(52, (int)results[49], "the last reply of the batch");
            await a.KeyDeleteAsync(key).ConfigureAwait(false);
        }

        private async Task LockAsync()
        {
            IDatabase a = _First.GetDatabase();
            IDatabase b = _Second.GetDatabase();
            RedisKey key = _Prefix + "lock";
            CheckRunner.Same(true, await a.LockTakeAsync(key, "a", TimeSpan.FromSeconds(30)).ConfigureAwait(false), "take");
            CheckRunner.Same(false, await b.LockTakeAsync(key, "b", TimeSpan.FromSeconds(30)).ConfigureAwait(false), "a held lock is refused");
            CheckRunner.Same(false, await b.LockReleaseAsync(key, "b").ConfigureAwait(false), "another owner cannot release");
            CheckRunner.Same(true, await a.LockExtendAsync(key, "a", TimeSpan.FromSeconds(60)).ConfigureAwait(false), "extend");
            CheckRunner.Same(true, await a.LockReleaseAsync(key, "a").ConfigureAwait(false), "release");
            CheckRunner.Same(false, await b.KeyExistsAsync(key).ConfigureAwait(false), "gone");
        }

        private async Task ConcurrentAsync()
        {
            RedisKey key = _Prefix + "many";
            const string Script = "local n = tonumber(redis.call('GET', KEYS[1]) or '0') + 1 redis.call('SET', KEYS[1], n) return n";
            Task<RedisResult>[] tasks = Enumerable.Range(0, 400).Select(i => (i % 2 == 0 ? _First : _Second).GetDatabase().ScriptEvaluateAsync(Script, new RedisKey[] { key })).ToArray();
            RedisResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            CheckRunner.Same(400, results.Select(r => (int)r).Distinct().Count(), "distinct results");
            CheckRunner.Same(400, (int)await _First.GetDatabase().StringGetAsync(key).ConfigureAwait(false), "the total");
            await _First.GetDatabase().KeyDeleteAsync(key).ConfigureAwait(false);
        }

        private static IServer Server(ConnectionMultiplexer connection)
        {
            EndPoint endpoint = connection.GetEndPoints()[0];
            return connection.GetServer(endpoint);
        }
    }
}
