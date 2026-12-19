namespace Test.Performance
{
    /// <summary>
    /// The Lua scripts of the script workloads (archive/EVAL_SUPPORT_PLAN.md E13). They are written for this benchmark after
    /// the patterns that libraries use, not copied from one.
    /// </summary>
    public static class BenchScripts
    {
        #region Public-Members

        /// <summary>
        /// Release a lock: delete the key if it holds the caller's token. KEYS: lock. ARGV: token. Uses only its
        /// declared key, so it takes the shared path.
        /// </summary>
        public static readonly BenchScript CompareAndDelete = new BenchScript("bench_cad",
            "if redis.call('GET', KEYS[1]) == ARGV[1] then\n"
            + "  return redis.call('DEL', KEYS[1])\n"
            + "end\n"
            + "return 0");

        /// <summary>
        /// Token bucket. KEYS: bucket. ARGV: tokens per second, capacity, now in milliseconds, tokens wanted. Answers
        /// 1 when allowed, otherwise 0. Uses only its declared key, so it takes the shared path.
        /// </summary>
        public static readonly BenchScript TokenBucket = new BenchScript("bench_token_bucket",
            "local rate = tonumber(ARGV[1])\n"
            + "local capacity = tonumber(ARGV[2])\n"
            + "local now = tonumber(ARGV[3])\n"
            + "local wanted = tonumber(ARGV[4])\n"
            + "local state = redis.call('HMGET', KEYS[1], 'tokens', 'ts')\n"
            + "local tokens = tonumber(state[1]) or capacity\n"
            + "local last = tonumber(state[2]) or now\n"
            + "local elapsed = math.max(0, now - last)\n"
            + "tokens = math.min(capacity, tokens + elapsed * rate / 1000)\n"
            + "local allowed = 0\n"
            + "if tokens >= wanted then\n"
            + "  tokens = tokens - wanted\n"
            + "  allowed = 1\n"
            + "end\n"
            + "redis.call('HSET', KEYS[1], 'tokens', tostring(tokens), 'ts', ARGV[3])\n"
            + "redis.call('PEXPIRE', KEYS[1], math.ceil(capacity / rate * 1000) + 1000)\n"
            + "return allowed");

        /// <summary>
        /// Compute-heavy script without commands. ARGV: iterations. Its loop has no literal end, so it runs alone.
        /// </summary>
        public static readonly BenchScript Compute = new BenchScript("bench_compute",
            "local n = tonumber(ARGV[1])\n"
            + "local a = 0\n"
            + "local t = {}\n"
            + "for i = 1, n do\n"
            + "  a = (a * 31 + i) % 1000003\n"
            + "  t[i % 64 + 1] = a\n"
            + "end\n"
            + "return a");

        /// <summary>
        /// INCR of every declared key: a script of as many commands as it has keys.
        /// </summary>
        public static readonly BenchScript IncrementAll = new BenchScript("bench_incr_all",
            "for i = 1, #KEYS do\n"
            + "  redis.call('INCR', KEYS[i])\n"
            + "end\n"
            + "return #KEYS");

        /// <summary>
        /// Queue, step 1: add a job. KEYS: id counter, waiting list, event stream. ARGV: key prefix, data, now. Builds
        /// the job's key itself, as BullMQ does, so it runs alone.
        /// </summary>
        public static readonly BenchScript JobAdd = new BenchScript("bench_job_add",
            "local id = redis.call('INCR', KEYS[1])\n"
            + "local job = ARGV[1] .. id\n"
            + "redis.call('HSET', job, 'name', 'work', 'data', ARGV[2], 'opts', '{\"attempts\":3}', 'timestamp', ARGV[3], 'delay', 0, 'priority', 0)\n"
            + "redis.call('LPUSH', KEYS[2], id)\n"
            + "redis.call('XADD', KEYS[3], 'MAXLEN', '~', 10000, '*', 'event', 'waiting', 'jobId', id)\n"
            + "return id");

        /// <summary>
        /// Queue, step 2: move a job to the active list, lock it, and answer its id and its hash. KEYS: waiting list,
        /// active list, event stream. ARGV: key prefix, lock token, lock milliseconds, now.
        /// </summary>
        public static readonly BenchScript JobTake = new BenchScript("bench_job_take",
            "local id = redis.call('RPOPLPUSH', KEYS[1], KEYS[2])\n"
            + "if not id then\n"
            + "  return false\n"
            + "end\n"
            + "local job = ARGV[1] .. id\n"
            + "redis.call('SET', job .. ':lock', ARGV[2], 'PX', ARGV[3])\n"
            + "redis.call('HSET', job, 'processedOn', ARGV[4])\n"
            + "redis.call('HINCRBY', job, 'attemptsMade', 1)\n"
            + "redis.call('XADD', KEYS[3], 'MAXLEN', '~', 10000, '*', 'event', 'active', 'jobId', id)\n"
            + "return {id, redis.call('HGETALL', job)}");

        /// <summary>
        /// Queue, step 3: complete a job and keep the last completed ones. KEYS: active list, completed sorted set,
        /// event stream. ARGV: key prefix, job id, lock token, now, result, completed jobs to keep. Answers 1.
        /// </summary>
        public static readonly BenchScript JobFinish = new BenchScript("bench_job_finish",
            "local job = ARGV[1] .. ARGV[2]\n"
            + "local lock = job .. ':lock'\n"
            + "if redis.call('GET', lock) ~= ARGV[3] then\n"
            + "  return -2\n"
            + "end\n"
            + "redis.call('DEL', lock)\n"
            + "if redis.call('LREM', KEYS[1], -1, ARGV[2]) == 0 then\n"
            + "  return -3\n"
            + "end\n"
            + "redis.call('HSET', job, 'finishedOn', ARGV[4], 'returnvalue', ARGV[5])\n"
            + "redis.call('ZADD', KEYS[2], ARGV[4], ARGV[2])\n"
            + "local last = -1 - tonumber(ARGV[6])\n"
            + "local old = redis.call('ZRANGE', KEYS[2], 0, last)\n"
            + "if #old > 0 then\n"
            + "  for _, id in ipairs(old) do\n"
            + "    redis.call('DEL', ARGV[1] .. id)\n"
            + "  end\n"
            + "  redis.call('ZREMRANGEBYRANK', KEYS[2], 0, last)\n"
            + "end\n"
            + "redis.call('XADD', KEYS[3], 'MAXLEN', '~', 10000, '*', 'event', 'completed', 'jobId', ARGV[2], 'returnvalue', ARGV[5])\n"
            + "return 1");

        #endregion
    }
}
