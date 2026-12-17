namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The commands that a script on the shared path may call, and which of their arguments are keys. A command is here only
    /// when it touches no other key, never the whole container, and does not take much longer than its data needs. A command
    /// that is missing only makes the script run alone in its database.
    /// </summary>
    internal static class ScriptKeyLayouts
    {
        #region Private-Members

        private static readonly Dictionary<string, ScriptKeyLayoutEnum> _Layouts = Create();

        #endregion

        #region Internal-Members

        /// <summary>Upper-case names and layouts.</summary>
        internal static IReadOnlyDictionary<string, ScriptKeyLayoutEnum> All => _Layouts;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether an argument is a key.
        /// </summary>
        /// <param name="layout">Layout of the command.</param>
        /// <param name="argument">Position of the argument; the first after the command name is 1.</param>
        /// <returns>True when it is a key.</returns>
        internal static bool IsKey(ScriptKeyLayoutEnum layout, int argument)
        {
            switch (layout)
            {
                case ScriptKeyLayoutEnum.None: return false;
                case ScriptKeyLayoutEnum.First: return argument == 1;
                case ScriptKeyLayoutEnum.FirstTwo: return argument <= 2;
                case ScriptKeyLayoutEnum.EverySecond: return argument % 2 == 1;
                default: return true;
            }
        }

        /// <summary>
        /// Whether any argument from a position on is a key.
        /// </summary>
        /// <param name="layout">Layout of the command.</param>
        /// <param name="argument">Position.</param>
        /// <returns>True when one is, or would be if it were given.</returns>
        internal static bool HasKeyFrom(ScriptKeyLayoutEnum layout, int argument)
        {
            switch (layout)
            {
                case ScriptKeyLayoutEnum.None: return false;
                case ScriptKeyLayoutEnum.First: return argument <= 1;
                case ScriptKeyLayoutEnum.FirstTwo: return argument <= 2;
                default: return true;
            }
        }

        #endregion

        #region Private-Methods

        private static Dictionary<string, ScriptKeyLayoutEnum> Create()
        {
            Dictionary<string, ScriptKeyLayoutEnum> layouts = new Dictionary<string, ScriptKeyLayoutEnum>(StringComparer.Ordinal);
            Add(layouts, ScriptKeyLayoutEnum.None, "PING ECHO TIME PUBLISH");
            Add(layouts, ScriptKeyLayoutEnum.First,
                "GET SET SETNX SETEX PSETEX GETSET GETDEL GETEX APPEND STRLEN INCR INCRBY INCRBYFLOAT DECR DECRBY GETRANGE SETRANGE SUBSTR"
                + " EXPIRE PEXPIRE EXPIREAT PEXPIREAT TTL PTTL EXPIRETIME PEXPIRETIME PERSIST TYPE DUMP RESTORE"
                + " SETBIT GETBIT BITCOUNT BITPOS BITFIELD BITFIELD_RO PFADD"
                + " HGET HSET HSETNX HMGET HMSET HGETALL HKEYS HVALS HLEN HEXISTS HDEL HINCRBY HINCRBYFLOAT HSTRLEN HRANDFIELD HSCAN"
                + " HEXPIRE HPEXPIRE HEXPIREAT HPEXPIREAT HTTL HPTTL HEXPIRETIME HPEXPIRETIME HPERSIST HGETDEL HGETEX HSETEX"
                + " LPUSH RPUSH LPUSHX RPUSHX LPOP RPOP LLEN LRANGE LINDEX LSET LREM LTRIM LINSERT LPOS"
                + " SADD SREM SISMEMBER SMISMEMBER SMEMBERS SCARD SPOP SRANDMEMBER SSCAN"
                + " ZADD ZREM ZSCORE ZMSCORE ZCARD ZCOUNT ZLEXCOUNT ZINCRBY ZRANK ZREVRANK ZRANGE ZREVRANGE ZRANGEBYSCORE ZREVRANGEBYSCORE"
                + " ZRANGEBYLEX ZREVRANGEBYLEX ZREMRANGEBYSCORE ZREMRANGEBYRANK ZREMRANGEBYLEX ZPOPMIN ZPOPMAX ZRANDMEMBER ZSCAN"
                + " GEOADD GEOPOS GEODIST GEOHASH GEOSEARCH"
                + " XADD XLEN XRANGE XREVRANGE XDEL XTRIM XACK XPENDING XCLAIM XAUTOCLAIM");
            Add(layouts, ScriptKeyLayoutEnum.FirstTwo, "RENAME RENAMENX LMOVE RPOPLPUSH SMOVE ZRANGESTORE GEOSEARCHSTORE");
            Add(layouts, ScriptKeyLayoutEnum.All, "DEL UNLINK EXISTS TOUCH MGET SINTER SUNION SDIFF SINTERSTORE SUNIONSTORE SDIFFSTORE PFCOUNT PFMERGE");
            Add(layouts, ScriptKeyLayoutEnum.EverySecond, "MSET MSETNX");
            return layouts;
        }

        private static void Add(Dictionary<string, ScriptKeyLayoutEnum> layouts, ScriptKeyLayoutEnum layout, string names)
        {
            foreach (string name in names.Split(' ')) layouts.Add(name, layout);
        }

        #endregion
    }
}
