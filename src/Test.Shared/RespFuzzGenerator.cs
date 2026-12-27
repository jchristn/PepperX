namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// Seeded random RESP commands for the differential fuzzer (M20-05, T-FUZ). The sequence depends only on the seed
    /// (and the command list passed in), never on replies, so a seed reproduces the same commands on every run; only
    /// the key prefix differs. Keys come from a small pool per type, so commands meet existing values, wrong types,
    /// and missing keys. Every family of the command table is covered, from strings to vector sets, and every command
    /// in <c>arityCommands</c> is also sent bare to compare arity errors.
    /// <para>Never generated: commands whose replies are random or time-dependent (<c>RANDOMKEY</c>, <c>SPOP</c>,
    /// <c>SRANDMEMBER</c>, <c>HRANDFIELD</c>, <c>ZRANDMEMBER</c>, <c>VRANDMEMBER</c>, <c>TIME</c>, <c>INFO</c>,
    /// <c>CLIENT</c>, <c>OBJECT FREQ</c>/<c>IDLETIME</c>, <c>MEMORY</c>, <c>XINFO</c>, <c>TS.INFO</c>, <c>VINFO</c>,
    /// <c>VLINKS</c>, <c>XADD *</c>, <c>TS.ADD *</c>, SCAN cursors); commands that touch other databases or the whole
    /// server (<c>FLUSHALL</c>, <c>FLUSHDB</c>, <c>SWAPDB</c>, <c>MOVE</c>, <c>DBSIZE</c>, <c>KEYS</c> outside the
    /// prefix, <c>CONFIG SET</c>, <c>DEBUG</c>); blocking, pub/sub, and transaction commands; <c>FT.*</c> beyond arity
    /// (the Query Engine is integrated in M11E); <c>DUMP</c>/<c>RESTORE</c> (M11F); <c>OBJECT ENCODING</c> (M10-06 is
    /// open). Hash field order is compared as a set: after field-expiry commands Redis reorders a small hash by TTL
    /// (its listpackex encoding), which PepperX does not reproduce. Time series, lex-ordered sorted sets, and float
    /// counters keep to their own keys (see <c>Key</c>). The known crash inputs of the reference Redis are never produced: JSON paths with an index are never
    /// written with <c>JSON.SET</c>, arrays only receive numbers, <c>CF.RESERVE</c> never ends with a bare keyword,
    /// counts are small, and <c>XAUTOCLAIM</c>, <c>ZRANDMEMBER</c>, and <c>HRANDFIELD</c> are not sent.</para>
    /// </summary>
    public sealed class RespFuzzGenerator
    {
        #region Private-Members

        private static readonly string[] _Families = new string[]
        {
            "str", "flt", "bit", "hll", "key", "hash", "list", "set", "zset", "zlex", "geo", "stream", "json", "bf", "cf", "cms", "topk", "tdigest", "ts", "vset"
        };

        private static readonly string[] _Values = new string[] { "a", "b", "hello", "0", "1", "-1", "42", "3.5", "x y", "", "10", "007" };
        private static readonly string[] _Fields = new string[] { "f0", "f1", "f2", "f3", "f4" };
        private static readonly string[] _Members = new string[] { "m0", "m1", "m2", "m3", "m4", "1", "2", "3" };
        private static readonly string[] _Scores = new string[] { "0", "1", "2", "2.5", "-3", "10", "100", "-0.5", "+inf", "-inf" };
        private static readonly string[] _Floats = new string[] { "1.5", "-0.5", "2", "0.25", "10" };

        private static readonly string[] _JsonDocs = new string[]
        {
            "{\"a\":1,\"b\":[1,2,3],\"c\":\"x\",\"d\":{\"e\":true}}",
            "{\"a\":2.5,\"c\":\"yy\",\"d\":{\"e\":false,\"a\":3}}",
            "{\"b\":[],\"c\":\"\"}",
            "[1,2,3]",
            "\"str\"",
            "7",
            "null"
        };

        private static readonly string[] _JsonPaths = new string[] { "$", "$.a", "$.b", "$.c", "$.d", "$.d.e", "$..a", "$.nope", ".", ".a", ".c" };

        private static readonly double[][] _Places = new double[][]
        {
            new double[] { 13.361389, 38.115556 },
            new double[] { 15.087269, 37.502669 },
            new double[] { -122.4194, 37.7749 },
            new double[] { 2.3522, 48.8566 },
            new double[] { 139.6917, 35.6895 },
            new double[] { 13.583333, 37.316667 }
        };

        private static readonly string[][] _Vectors = new string[][]
        {
            new string[] { "1", "0", "0" },
            new string[] { "0", "1", "0" },
            new string[] { "0", "0", "1" },
            new string[] { "1", "1", "0" },
            new string[] { "0.5", "0.25", "1" },
            new string[] { "-1", "0.5", "0.75" }
        };

        private readonly Random _Random;
        private readonly string _Prefix;
        private readonly string _Label;
        private readonly IReadOnlyList<string> _ArityCommands;
        private readonly Dictionary<string, long> _Counters = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly bool _BinaryKeys;

        // The binary key alphabet (M24-13, PEPPERX_FUZZ_KEYS=binary). Each char stands for one byte (0x00 to 0xFF):
        // a control byte, lone and invalid bytes, an overlong form, an encoded surrogate, a truncated sequence, valid two-
        // and three-byte characters, and CR LF TAB. A pool slot always maps to the same suffix, so the pool keeps its size
        // and commands still meet each other's keys. The control byte is 0x1F, not NUL: since 0.7.0 a key is a file path
        // and PepperX refuses a key holding NUL (archive/FILE_PROTOCOLS_PLAN.md F15), a known incompatibility with Redis.
        private static readonly string[] _BinarySlots = new string[]
        {
            "\u001f", "\u00ff\u0080", "\u00c3\u00a9\u00ed\u00a0\u0080"
        };

        private static readonly string[] _BinaryMissing = new string[]
        {
            "\u00c0\u0080", "\r\n\t \u00e2\u0082"
        };

        #endregion

        #region Public-Members

        /// <summary>
        /// The seed.
        /// </summary>
        public int Seed { get; }

        /// <summary>
        /// The share of commands, from 0 to 1, that are bare command names from <c>arityCommands</c>.
        /// </summary>
        public double ArityShare { get; set; } = 0.04;

        /// <summary>
        /// True when keys use the binary alphabet. Every key then holds bytes that are not valid UTF-8 (or 0x1F, CR, LF),
        /// each char of a key standing for one byte: send the arguments with <see cref="Encode"/>.
        /// </summary>
        public bool BinaryKeys => _BinaryKeys;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed.</param>
        /// <param name="prefix">Key prefix (letters, digits, colon); every key generated starts with it.</param>
        /// <param name="arityCommands">Commands that need at least one argument, sorted, sent bare for arity errors.</param>
        public RespFuzzGenerator(int seed, string prefix, IReadOnlyList<string> arityCommands) : this(seed, prefix, arityCommands, false)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed.</param>
        /// <param name="prefix">Key prefix (letters, digits, colon); every key generated starts with it.</param>
        /// <param name="arityCommands">Commands that need at least one argument, sorted, sent bare for arity errors.</param>
        /// <param name="binaryKeys">Use the binary key alphabet. The command sequence for a seed is the same as with text
        /// keys; only the keys' suffixes differ.</param>
        public RespFuzzGenerator(int seed, string prefix, IReadOnlyList<string> arityCommands, bool binaryKeys)
        {
            _BinaryKeys = binaryKeys;
            Seed = seed;
            _Random = new Random(seed);
            _Prefix = prefix ?? throw new ArgumentNullException(nameof(prefix));
            _Label = prefix.Replace(":", String.Empty, StringComparison.Ordinal);
            _ArityCommands = arityCommands ?? Array.Empty<string>();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The next command.
        /// </summary>
        /// <returns>Command.</returns>
        public RespFuzzCommand Next()
        {
            if (_ArityCommands.Count > 0 && _Random.NextDouble() < ArityShare)
            {
                return Exact(_ArityCommands[_Random.Next(_ArityCommands.Count)]);
            }

            string family = _Families[_Random.Next(_Families.Length)];
            switch (family)
            {
                case "str": return Strings();
                case "flt": return Floats();
                case "bit": return Bits();
                case "hll": return HyperLogLog();
                case "key": return Keys();
                case "hash": return Hashes();
                case "list": return Lists();
                case "set": return Sets();
                case "zset": return SortedSets();
                case "zlex": return LexSortedSets();
                case "geo": return Geo();
                case "stream": return Streams();
                case "json": return Json();
                case "bf": return Bloom();
                case "cf": return Cuckoo();
                case "cms": return CountMin();
                case "topk": return TopK();
                case "tdigest": return TDigest();
                case "ts": return TimeSeries();
                default: return VectorSets();
            }
        }

        /// <summary>
        /// The bytes of a command's arguments: Latin-1 (one byte per char) with the binary key alphabet, UTF-8 otherwise.
        /// Every argument other than a key is ASCII, so both agree on them.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="binaryKeys">True for the binary key alphabet.</param>
        /// <returns>The arguments as bytes.</returns>
        public static byte[][] Encode(IReadOnlyList<string> args, bool binaryKeys)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            byte[][] bytes = new byte[args.Count][];
            for (int i = 0; i < args.Count; i++) bytes[i] = binaryKeys ? System.Text.Encoding.Latin1.GetBytes(args[i]) : System.Text.Encoding.UTF8.GetBytes(args[i]);
            return bytes;
        }

        #endregion

        #region Private-Methods: families

        private RespFuzzCommand Strings()
        {
            string k = Key("str");
            switch (_Random.Next(22))
            {
                case 0: return Exact("SET", k, Value());
                case 1: return Exact("SET", k, Value(), Pick("NX", "XX", "GET", "KEEPTTL"));
                case 2: return Exact("SET", k, Value(), "EX", "100000");
                case 3: return Exact("GET", k);
                case 4: return Exact("SETNX", k, Value());
                case 5: return Exact("SETRANGE", k, Int(0, 12), Value());
                case 6: return Exact("GETRANGE", k, Int(-6, 6), Int(-6, 12));
                case 7: return Exact("APPEND", k, Value());
                case 8: return Exact("STRLEN", k);
                case 9: return Exact("INCR", k);
                case 10: return Exact("INCRBY", k, Int(-100, 100));
                case 11: return Exact("DECR", k);
                case 12: return Exact("DECRBY", k, Int(-5, 5));
                case 13: return Exact("INCRBY", k, Int(-3, 3));
                case 14: return Exact("MSET", k, Value(), Key("str"), Value());
                case 15: return Exact("MGET", k, Key("str"), Key("str"));
                case 16: return Exact("MSETNX", k, Value(), Key("str"), Value());
                case 17: return Exact("GETDEL", k);
                case 18: return Exact("GETEX", k, "PERSIST");
                case 19: return Exact("GETSET", k, Value());
                case 20: return Exact("LCS", k, Key("str"));
                default: return Exact("SUBSTR", k, Int(0, 3), Int(0, 8));
            }
        }

        private RespFuzzCommand Floats()
        {
            // INCRBYFLOAT on keys that only ever hold binary-exact numbers: Redis adds in long double and PepperX in
            // double (a recorded deviation), so a value such as -2304.01 built by APPEND would print differently.
            string k = Key("flt");
            switch (_Random.Next(5))
            {
                case 0: return Exact("SET", k, Pick("0", "1.5", "-2", "10"));
                case 1:
                case 2: return Exact("INCRBYFLOAT", k, Pick(_Floats));
                case 3: return Exact("GET", k);
                default: return Exact("INCRBY", k, Int(-2, 2));
            }
        }

        private RespFuzzCommand Bits()
        {
            string k = Key("bit");
            switch (_Random.Next(9))
            {
                case 0: return Exact("SETBIT", k, Int(0, 63), Int(0, 1));
                case 1: return Exact("GETBIT", k, Int(0, 70));
                case 2: return Exact("BITCOUNT", k);
                case 3: return Exact("BITCOUNT", k, Int(-3, 3), Int(-3, 8), Pick("BYTE", "BIT"));
                case 4: return Exact("BITPOS", k, Int(0, 1));
                case 5: return Exact("BITPOS", k, Int(0, 1), Int(0, 2), Int(-1, 8), Pick("BYTE", "BIT"));
                case 6: return Exact("BITOP", Pick("AND", "OR", "XOR"), Key("bit"), k, Key("bit"));
                case 7: return Exact("BITOP", "NOT", Key("bit"), k);
                default:
                    return Exact("BITFIELD", k, "GET", Pick("u8", "i8", "u4"), Int(0, 16), "OVERFLOW", Pick("WRAP", "SAT", "FAIL"),
                        "INCRBY", Pick("u4", "i5", "u8"), Int(0, 12), Int(-20, 20), "SET", "i8", Int(0, 8), Int(-128, 127));
            }
        }

        private RespFuzzCommand HyperLogLog()
        {
            string k = Key("hll");
            switch (_Random.Next(4))
            {
                case 0: return Exact("PFADD", k, Value(), Value(), Pick(_Members));
                case 1: return Exact("PFCOUNT", k);
                case 2: return Exact("PFCOUNT", k, Key("hll"));
                default: return Exact("PFMERGE", Key("hll"), k, Key("hll"));
            }
        }

        private RespFuzzCommand Keys()
        {
            string fam = SharedFamily();
            string k = Key(fam);
            switch (_Random.Next(17))
            {
                case 0: return Exact("EXISTS", k, Key(fam), k);
                case 1: return Exact("DEL", k);
                case 2: return Exact("UNLINK", k, Key(fam));
                case 3: return Exact("TYPE", k);
                case 4: return Exact("RENAME", k, Key(fam));
                case 5: return Exact("RENAMENX", k, Key(fam));
                // No COPY: Redis refuses it for the sketches and vector sets, and PepperX copies them (docs/RESP_COMPATIBILITY.md). A key
                // of any family can hold one. The keyspace cases of each type cover COPY.
                case 6: return Exact("EXISTS", k);
                case 7: return Exact("TYPE", Key(fam));
                case 8: return Exact("EXPIRE", k, Pick("1000", "100000"), Pick("NX", "XX", "GT", "LT"));
                case 9: return Exact("PEXPIRE", k, "100000000");
                case 10: return Exact("PERSIST", k);
                case 11: return Near(1, "TTL", k);
                case 12: return Near(1500, "PTTL", k);
                case 13: return Exact("TOUCH", k, Key(fam));
                case 14: return Unordered("KEYS", _Prefix + fam + "*");
                case 15: return Exact("EXPIRE", k, "-1");
                default: return Exact("SORT", Key("list"), Pick("ASC", "DESC", "ALPHA"), "LIMIT", Int(0, 2), Int(1, 4));
            }
        }

        private RespFuzzCommand Hashes()
        {
            string k = Key("hash");
            switch (_Random.Next(22))
            {
                case 0: return Exact("HSET", k, Field(), Value());
                case 1: return Exact("HSET", k, Field(), Value(), Field(), Value());
                case 2: return Exact("HGET", k, Field());
                case 3: return Exact("HMGET", k, Field(), Field());
                case 4: return Exact("HDEL", k, Field(), Field());
                case 5: return Exact("HLEN", k);
                case 6: return Exact("HEXISTS", k, Field());
                case 7: return Exact("HINCRBY", k, Field(), Int(-10, 10));
                case 8: return Exact("HINCRBYFLOAT", k, Field(), Pick(_Floats));
                case 9: return Unordered("HKEYS", k);
                case 10: return Unordered("HVALS", k);
                case 11: return Pairs("HGETALL", k);
                case 12: return Exact("HSETNX", k, Field(), Value());
                case 13: return Exact("HSTRLEN", k, Field());
                case 14: return Exact("HGETDEL", k, "FIELDS", "2", Field(), Field());
                case 15: return Exact("HEXPIRE", k, "100000", "FIELDS", "2", Field(), Field());
                case 16: return Exact("HPERSIST", k, "FIELDS", "1", Field());
                case 17: return Near(1, "HTTL", k, "FIELDS", "2", Field(), Field());
                case 18: return Exact("HSETEX", k, Pick("FNX", "FXX"), "EX", "100000", "FIELDS", "1", Field(), Value());
                case 19: return Exact("HGETEX", k, "PERSIST", "FIELDS", "1", Field());
                case 20: return Exact("HEXPIRE", k, "100000", Pick("NX", "XX", "GT", "LT"), "FIELDS", "1", Field());
                default: return Exact("HMSET", k, Field(), Value());
            }
        }

        private RespFuzzCommand Lists()
        {
            string k = Key("list");
            switch (_Random.Next(20))
            {
                case 0: return Exact("LPUSH", k, Value(), Value());
                case 1: return Exact("RPUSH", k, Value(), Value(), Value());
                case 2: return Exact(Pick("LPUSHX", "RPUSHX"), k, Value());
                case 3: return Exact(Pick("LPOP", "RPOP"), k);
                case 4: return Exact(Pick("LPOP", "RPOP"), k, Int(0, 3));
                case 5: return Exact("LRANGE", k, Int(-5, 3), Int(-3, 6));
                case 6: return Exact("LINDEX", k, Int(-4, 4));
                case 7: return Exact("LLEN", k);
                case 8: return Exact("LSET", k, Int(-3, 3), Value());
                case 9: return Exact("LINSERT", k, Pick("BEFORE", "AFTER"), Value(), Value());
                case 10: return Exact("LREM", k, Int(-2, 2), Value());
                case 11: return Exact("LTRIM", k, Int(0, 2), Int(-2, 8));
                case 12: return Exact("LPOS", k, Value());
                case 13: return Exact("LPOS", k, Value(), "RANK", Pick("1", "-1", "2"), "COUNT", Int(0, 3));
                case 14: return Exact("LMOVE", k, Key("list"), Pick("LEFT", "RIGHT"), Pick("LEFT", "RIGHT"));
                case 15: return Exact("RPOPLPUSH", k, Key("list"));
                case 16: return Exact("LMPOP", "2", k, Key("list"), Pick("LEFT", "RIGHT"), "COUNT", Int(1, 3));
                case 17: return Exact("RPUSH", k, Int(0, 9), Int(0, 9), Int(0, 9));
                case 18: return Exact("SORT", k, Pick("ASC", "DESC"));
                default: return Exact("SORT_RO", k, "ALPHA", Pick("ASC", "DESC"));
            }
        }

        private RespFuzzCommand Sets()
        {
            string k = Key("set");
            switch (_Random.Next(16))
            {
                case 0: return Exact("SADD", k, Member(), Member(), Member());
                case 1: return Exact("SREM", k, Member(), Member());
                case 2: return Unordered("SMEMBERS", k);
                case 3: return Exact("SISMEMBER", k, Member());
                case 4: return Exact("SMISMEMBER", k, Member(), Member());
                case 5: return Exact("SCARD", k);
                case 6: return Unordered("SINTER", k, Key("set"));
                case 7: return Unordered("SUNION", k, Key("set"));
                case 8: return Unordered("SDIFF", k, Key("set"));
                case 9: return Exact(Pick("SINTERSTORE", "SUNIONSTORE", "SDIFFSTORE"), Key("set"), k, Key("set"));
                case 10: return Exact("SINTERCARD", "2", k, Key("set"));
                case 11: return Exact("SINTERCARD", "2", k, Key("set"), "LIMIT", Int(0, 2));
                case 12: return Exact("SMOVE", k, Key("set"), Member());
                case 13: return Exact("SADD", k, Int(0, 20), Int(0, 20));
                case 14: return Exact("SORT", k);
                default: return Unordered("SUNION", k);
            }
        }

        private RespFuzzCommand SortedSets()
        {
            string k = Key("zset");
            switch (_Random.Next(26))
            {
                case 0: return Exact("ZADD", k, Pick(_Scores), Member(), Pick(_Scores), Member());
                case 1: return Exact("ZADD", k, Pick("NX", "XX", "GT", "LT", "CH"), Pick(_Scores), Member());
                case 2: return Exact("ZADD", k, "INCR", Pick(_Scores), Member());
                case 3: return Exact("ZSCORE", k, Member());
                case 4: return Exact("ZINCRBY", k, Pick("1", "-2", "0.5"), Member());
                case 5: return Exact("ZRANGE", k, Int(-3, 2), Int(-2, 5));
                case 6: return Exact("ZRANGE", k, "0", "-1", "WITHSCORES");
                case 7: return Exact("ZRANGE", k, Pick("-inf", "(0", "1"), Pick("+inf", "(10", "2.5"), "BYSCORE", "LIMIT", Int(0, 2), Int(-1, 3));
                case 8: return Exact("ZRANGE", k, Pick("+inf", "10"), Pick("-inf", "0"), "BYSCORE", "REV", "WITHSCORES");
                case 9: return Exact("ZRANGEBYSCORE", k, Pick("-inf", "0"), Pick("+inf", "2"));
                case 10: return Exact("ZREVRANGE", k, "0", Int(-1, 3), "WITHSCORES");
                case 11: return Exact("ZRANK", k, Member());
                case 12: return Exact("ZREVRANK", k, Member(), "WITHSCORE");
                case 13: return Exact("ZREM", k, Member(), Member());
                case 14: return Exact("ZCARD", k);
                case 15: return Exact("ZCOUNT", k, Pick("-inf", "(1", "0"), Pick("+inf", "2.5", "(10"));
                case 16: return Exact("ZRANGEBYSCORE", k, Pick("(1", "-inf"), Pick("10", "+inf"), "WITHSCORES", "LIMIT", Int(0, 1), Int(1, 3));
                case 17: return Exact("ZREVRANGEBYSCORE", k, Pick("+inf", "(10"), Pick("-inf", "0"));
                case 18: return Exact(Pick("ZPOPMIN", "ZPOPMAX"), k, Int(1, 3));
                case 19: return Exact("ZMSCORE", k, Member(), Member());
                case 20: return Exact(Pick("ZUNIONSTORE", "ZINTERSTORE"), Key("zset"), "2", k, Key("zset"), "WEIGHTS", "1", "2", "AGGREGATE", Pick("SUM", "MIN", "MAX"));
                case 21: return Exact("ZUNION", "2", k, Key("zset"), "WITHSCORES");
                case 22: return Exact("ZDIFF", "2", k, Key("zset"));
                case 23: return Exact("ZREMRANGEBYRANK", k, "0", Int(0, 1));
                case 24: return Exact("ZREMRANGEBYSCORE", k, Pick("-inf", "5"), Pick("0", "+inf"));
                default: return Exact("ZMPOP", "2", k, Key("zset"), Pick("MIN", "MAX"), "COUNT", Int(1, 2));
            }
        }

        private RespFuzzCommand LexSortedSets()
        {
            // Lex ranges are defined only when every member has the same score, so this family adds with score 0.
            string k = Key("zlex");
            switch (_Random.Next(6))
            {
                case 0:
                case 1: return Exact("ZADD", k, "0", Member(), "0", Member());
                case 2: return Exact("ZRANGEBYLEX", k, Pick("-", "[m1", "(m0", "[1"), Pick("+", "[m3", "(m4", "(3"));
                case 3: return Exact("ZREVRANGEBYLEX", k, Pick("+", "[m3"), Pick("-", "(m0"), "LIMIT", "0", Int(1, 3));
                case 4: return Exact("ZLEXCOUNT", k, Pick("-", "[m1"), Pick("+", "(m3"));
                default: return Exact("ZREMRANGEBYLEX", k, Pick("[m0", "(m1"), Pick("[m1", "(m3"));
            }
        }

        private RespFuzzCommand Geo()
        {
            string k = Key("geo");
            switch (_Random.Next(8))
            {
                case 0:
                case 1:
                {
                    int i = _Random.Next(_Places.Length);
                    return Exact("GEOADD", k, D(_Places[i][0]), D(_Places[i][1]), "p" + i);
                }
                case 2: return Exact("GEOHASH", k, Place(), Place());
                case 3: return Near(1e-9, "GEOPOS", k, Place(), Place());
                case 4: return Near(1e-6, "GEODIST", k, Place(), Place(), Pick("m", "km", "mi"));
                case 5: return Exact("GEOSEARCH", k, "FROMLONLAT", "15", "37", "BYRADIUS", Pick("100", "300", "20000"), "km", Pick("ASC", "DESC"));
                case 6: return Exact("GEOSEARCH", k, "FROMMEMBER", Place(), "BYBOX", "400", "400", "km", "ASC", "COUNT", Int(1, 3));
                default: return Exact("ZCARD", k);
            }
        }

        private RespFuzzCommand Streams()
        {
            string k = Key("stream");
            switch (_Random.Next(14))
            {
                case 0:
                case 1:
                case 2: return Exact("XADD", k, NextId(k), Field(), Value());
                case 3: return Exact("XADD", k, "MAXLEN", "=", Int(1, 4), NextId(k), Field(), Value());
                case 4: return Exact("XLEN", k);
                case 5: return Exact("XRANGE", k, "-", "+", "COUNT", Int(1, 4));
                case 6: return Exact("XREVRANGE", k, "+", "-");
                case 7: return Exact("XDEL", k, "1-" + Int(1, 8));
                case 8: return Exact("XTRIM", k, Pick("MAXLEN", "MINID"), Pick("2", "1-3"));
                case 9: return Exact("XREAD", "COUNT", Int(1, 3), "STREAMS", k, Pick("0", "1-2"));
                case 10: return Exact("XGROUP", "CREATE", k, Pick("g1", "g2"), Pick("0", "$"), "MKSTREAM");
                case 11: return Exact("XREADGROUP", "GROUP", Pick("g1", "g2"), Pick("c1", "c2"), "COUNT", Int(1, 3), "STREAMS", k, ">");
                case 12: return Exact("XACK", k, Pick("g1", "g2"), "1-" + Int(1, 6));
                default: return Exact("XPENDING", k, Pick("g1", "g2"));
            }
        }

        private RespFuzzCommand Json()
        {
            string k = Key("json");
            switch (_Random.Next(20))
            {
                case 0:
                case 1: return Exact("JSON.SET", k, "$", Pick(_JsonDocs));
                case 2: return Exact("JSON.SET", k, "$", Pick(_JsonDocs), Pick("NX", "XX"));
                case 3: return Exact("JSON.SET", k, Pick("$.a", "$.c", "$.z"), Pick("5", "\"s\"", "{\"q\":1}", "false"));
                case 4: return Exact("JSON.GET", k);
                case 5: return Exact("JSON.GET", k, JsonPath());
                case 6: return Exact("JSON.NUMINCRBY", k, Pick("$.a", "$..a", ".a"), Int(-3, 3));
                case 7: return Exact("JSON.STRAPPEND", k, Pick("$.c", ".c"), "\"z\"");
                case 8: return Exact("JSON.STRLEN", k, Pick("$.c", "$..c"));
                case 9: return Exact("JSON.ARRAPPEND", k, "$.b", Int(0, 9), Int(0, 9));
                case 10: return Exact("JSON.ARRLEN", k, Pick("$.b", "$", "$.c"));
                case 11: return Exact("JSON.ARRPOP", k, "$.b");
                case 12: return Exact("JSON.ARRINDEX", k, "$.b", Int(0, 4));
                case 13: return Exact("JSON.ARRINSERT", k, "$.b", Int(0, 2), Int(0, 9));
                case 14: return Exact("JSON.TYPE", k, JsonPath());
                case 15: return Exact(Pick("JSON.DEL", "JSON.FORGET"), k, Pick("$.a", "$.d.e", "$..a", "$.nope"));
                case 16: return Exact("JSON.TOGGLE", k, Pick("$.d.e", "$.a"));
                case 17: return Exact(Pick("JSON.OBJKEYS", "JSON.OBJLEN"), k, Pick("$", "$.d", "$.a"));
                case 18: return Exact("JSON.MGET", k, Key("json"), Pick("$.a", "$.c"));
                default: return Exact("JSON.CLEAR", k, Pick("$.b", "$.d", "$"));
            }
        }

        private RespFuzzCommand Bloom()
        {
            string k = Key("bf");
            switch (_Random.Next(7))
            {
                case 0: return Exact("BF.ADD", k, Value());
                case 1: return Exact("BF.MADD", k, Value(), Member());
                case 2: return Exact("BF.EXISTS", k, Value());
                case 3: return Exact("BF.MEXISTS", k, Value(), Member());
                case 4: return Exact("BF.RESERVE", k, Pick("0.01", "0.001"), Pick("100", "1000"), "EXPANSION", Pick("2", "4"));
                case 5: return Exact("BF.CARD", k);
                default: return Exact("BF.INSERT", k, "NOCREATE", "ITEMS", Value());
            }
        }

        private RespFuzzCommand Cuckoo()
        {
            string k = Key("cf");
            switch (_Random.Next(7))
            {
                case 0: return Exact("CF.ADD", k, Value());
                case 1: return Exact("CF.ADDNX", k, Value());
                case 2: return Exact("CF.EXISTS", k, Value());
                case 3: return Exact("CF.DEL", k, Value());
                case 4: return Exact("CF.COUNT", k, Value());
                case 5: return Exact("CF.RESERVE", k, Pick("64", "1000"), "BUCKETSIZE", Pick("2", "4"));
                default: return Exact("CF.MEXISTS", k, Value(), Member());
            }
        }

        private RespFuzzCommand CountMin()
        {
            string k = Key("cms");
            switch (_Random.Next(4))
            {
                case 0: return Exact("CMS.INITBYDIM", k, Pick("100", "2000"), Pick("3", "5"));
                case 1: return Exact("CMS.INCRBY", k, Value(), Int(1, 5), Member(), Int(1, 3));
                case 2: return Exact("CMS.QUERY", k, Value(), Member());
                default: return Exact("CMS.INFO", k);
            }
        }

        private RespFuzzCommand TopK()
        {
            // A wide sketch: with few items the HeavyKeeper decay (random in Redis) never meets a collision.
            string k = Key("topk");
            switch (_Random.Next(5))
            {
                case 0: return Exact("TOPK.RESERVE", k, "3", "1000", "7", "0.9");
                case 1: return Exact("TOPK.ADD", k, Member(), Member());
                case 2: return Exact("TOPK.INCRBY", k, Member(), Int(1, 4));
                case 3: return Exact("TOPK.QUERY", k, Member(), Member());
                default: return Exact("TOPK.LIST", k, "WITHCOUNT");
            }
        }

        private RespFuzzCommand TDigest()
        {
            string k = Key("tdigest");
            switch (_Random.Next(8))
            {
                case 0: return Exact("TDIGEST.CREATE", k, "COMPRESSION", Pick("100", "50"));
                case 1:
                case 2: return Exact("TDIGEST.ADD", k, Int(0, 100), Int(0, 100), Int(-10, 10));
                case 3: return Near(1e-9, "TDIGEST.QUANTILE", k, Pick("0", "0.5", "0.9"), "1");
                case 4: return Exact(Pick("TDIGEST.MIN", "TDIGEST.MAX"), k);
                case 5: return Near(1e-9, "TDIGEST.CDF", k, Int(0, 100));
                case 6: return Exact(Pick("TDIGEST.RANK", "TDIGEST.REVRANK"), k, Int(0, 100));
                default: return Exact("TDIGEST.RESET", k);
            }
        }

        private RespFuzzCommand TimeSeries()
        {
            string k = Key("ts");
            switch (_Random.Next(10))
            {
                case 0: return Exact("TS.CREATE", k, "LABELS", "fz", _Label, "kind", Pick("a", "b"));
                case 1:
                case 2: return Exact("TS.ADD", k, NextTimestamp(k), Int(-50, 50), "LABELS", "fz", _Label);
                case 3: return Exact("TS.ADD", k, "1000", Int(0, 9), "ON_DUPLICATE", Pick("LAST", "MIN", "SUM", "BLOCK"), "LABELS", "fz", _Label);
                case 4: return Exact("TS.GET", k);
                case 5: return Exact("TS.RANGE", k, "-", "+");
                case 6: return Exact("TS.RANGE", k, "-", "+", "AGGREGATION", Pick("avg", "sum", "max", "count"), Pick("20", "50"));
                case 7: return Exact("TS.REVRANGE", k, "-", "+", "COUNT", Int(1, 3));
                case 8: return Exact("TS.DEL", k, "1000", Int(1000, 1050));
                default: return Unordered("TS.MRANGE", "-", "+", "FILTER", "fz=" + _Label);
            }
        }

        private RespFuzzCommand VectorSets()
        {
            string k = Key("vset");
            switch (_Random.Next(8))
            {
                case 0:
                case 1:
                {
                    int i = _Random.Next(_Vectors.Length);
                    return Exact("VADD", k, "VALUES", "3", _Vectors[i][0], _Vectors[i][1], _Vectors[i][2], "e" + i);
                }
                case 2: return Exact("VCARD", k);
                case 3: return Exact("VDIM", k);
                case 4: return Exact("VREM", k, "e" + _Random.Next(_Vectors.Length));
                case 5: return Exact("VISMEMBER", k, "e" + _Random.Next(_Vectors.Length));
                case 6: return Exact("VSETATTR", k, "e" + _Random.Next(_Vectors.Length), Pick("{\"n\":1}", "{\"n\":2,\"t\":\"x\"}", ""));
                default: return Exact("VGETATTR", k, "e" + _Random.Next(_Vectors.Length));
            }
        }

        #endregion

        #region Private-Methods: helpers

        private RespFuzzCommand Exact(params string[] args)
        {
            return new RespFuzzCommand(RespFuzzCompareEnum.Exact, 0, args);
        }

        private RespFuzzCommand Unordered(params string[] args)
        {
            return new RespFuzzCommand(RespFuzzCompareEnum.Unordered, 0, args);
        }

        private RespFuzzCommand Pairs(params string[] args)
        {
            return new RespFuzzCommand(RespFuzzCompareEnum.UnorderedPairs, 0, args);
        }

        private RespFuzzCommand Near(double tolerance, params string[] args)
        {
            return new RespFuzzCommand(RespFuzzCompareEnum.Near, tolerance, args);
        }

        private string Key(string family)
        {
            // Time series and lex-ordered sorted sets keep to their own keys: Redis's label index goes stale when RENAME
            // overwrites a key (a Redis bug PepperX does not copy), and lex ranges are defined only when every score is
            // equal.
            if (Isolated(family)) return Slot(family, _Random.Next(3));
            double roll = _Random.NextDouble();
            if (roll < 0.06) return Missing(_Random.Next(2));
            if (roll < 0.14) family = SharedFamily();
            return Slot(family, _Random.Next(3));
        }

        private string Slot(string family, int slot)
        {
            if (_BinaryKeys) return _Prefix + family + _BinarySlots[slot] + slot.ToString(CultureInfo.InvariantCulture);
            return _Prefix + family + slot.ToString(CultureInfo.InvariantCulture);
        }

        private string Missing(int slot)
        {
            if (_BinaryKeys) return _Prefix + "nx" + _BinaryMissing[slot] + slot.ToString(CultureInfo.InvariantCulture);
            return _Prefix + "nx" + slot.ToString(CultureInfo.InvariantCulture);
        }

        private string SharedFamily()
        {
            for (int i = 0; i < 64; i++)
            {
                string family = _Families[_Random.Next(_Families.Length)];
                if (!Isolated(family)) return family;
            }
            return "str";
        }

        private static bool Isolated(string family)
        {
            return family == "ts" || family == "zlex" || family == "flt";
        }

        private string Pick(params string[] options)
        {
            return options[_Random.Next(options.Length)];
        }

        private string Value()
        {
            return Pick(_Values);
        }

        private string Field()
        {
            return Pick(_Fields);
        }

        private string Member()
        {
            return Pick(_Members);
        }

        private string Place()
        {
            return "p" + _Random.Next(_Places.Length + 1);
        }

        private string JsonPath()
        {
            return Pick(_JsonPaths);
        }

        private string Int(int min, int max)
        {
            return _Random.Next(min, max + 1).ToString(CultureInfo.InvariantCulture);
        }

        private string NextId(string key)
        {
            return "1-" + Bump(key).ToString(CultureInfo.InvariantCulture);
        }

        private string NextTimestamp(string key)
        {
            return (1000 + 10 * Bump(key)).ToString(CultureInfo.InvariantCulture);
        }

        private long Bump(string key)
        {
            long n;
            _Counters.TryGetValue(key, out n);
            n++;
            _Counters[key] = n;
            return n;
        }

        private static string D(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
