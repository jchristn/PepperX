namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// The commands that a script on the shared path may call, and which of their arguments are keys. A command is here only
    /// when it touches no other key and never the whole container. A command that is missing only makes the script run alone in its
    /// database. <c>RENAME</c>, <c>RENAMENX</c>, and <c>RESTORE</c> are missing because they also use the time series that
    /// compaction rules link to their keys, and <c>SETRANGE</c>, <c>SETBIT</c>, and <c>BITFIELD</c> because they can make a value
    /// that is far larger than their arguments.
    /// </summary>
    internal static class ScriptKeyLayouts
    {
        #region Private-Members

        private static readonly Dictionary<string, ScriptKeyLayoutEnum> _Layouts = Create();

        // Their time does not depend on what the key holds. Writes to hashes are not here, because a search index reads the whole
        // hash again after each.
        private static readonly HashSet<string> _Loop = Names(
            "PING ECHO TIME EXISTS TOUCH DEL UNLINK SET SETNX SETEX PSETEX INCR INCRBY INCRBYFLOAT DECR DECRBY STRLEN TYPE"
            + " EXPIRE PEXPIRE EXPIREAT PEXPIREAT TTL PTTL EXPIRETIME PEXPIRETIME PERSIST"
            + " HLEN HEXISTS LLEN LPUSH RPUSH LPUSHX RPUSHX SCARD SISMEMBER SADD SREM ZCARD ZSCORE ZADD ZREM ZINCRBY XLEN");

        private static readonly HashSet<string> _Small = Names(
            "PUBLISH HSET HSETNX HMSET HDEL HINCRBY HINCRBYFLOAT HEXPIRE HPEXPIRE HEXPIREAT HPEXPIREAT HTTL HPTTL HEXPIRETIME HPEXPIRETIME"
            + " HPERSIST HSTRLEN SMISMEMBER ZMSCORE ZRANK ZREVRANK PFADD GEOADD GEOPOS GEODIST GEOHASH XACK XDEL MSET MSETNX");

        private static readonly HashSet<string> _Single = Names("GET GETSET GETDEL GETEX HGET HMGET HGETDEL HGETEX LMOVE RPOPLPUSH SMOVE");

        private static readonly HashSet<string> _Pops = Names("LPOP RPOP SPOP ZPOPMIN ZPOPMAX SRANDMEMBER HRANDFIELD ZRANDMEMBER");

        #endregion

        #region Internal-Members

        /// <summary>Upper-case names and layouts.</summary>
        internal static IReadOnlyDictionary<string, ScriptKeyLayoutEnum> All => _Layouts;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a command counts as a write in a script.
        /// </summary>
        /// <param name="name">Upper-case name.</param>
        /// <returns>True for a write, and for a command that is not known as a read.</returns>
        internal static bool IsWrite(string name)
        {
            if (name == "PING" || name == "ECHO" || name == "TIME") return false;
            return name == "PFCOUNT" || !DataTypeCommandParser.TryGetSpec(name, out DataTypeCommandSpec? spec) || spec!.IsWrite;
        }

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

        /// <summary>
        /// How the time of a command depends on what its keys hold.
        /// </summary>
        /// <param name="name">Upper-case name.</param>
        /// <param name="arguments">Arguments after the name.</param>
        /// <returns>The class.</returns>
        internal static ScriptCommandCostEnum Cost(string name, int arguments)
        {
            if (_Loop.Contains(name)) return ScriptCommandCostEnum.Constant;
            if (_Small.Contains(name)) return ScriptCommandCostEnum.Small;
            // Without a count they give one member.
            if (_Single.Contains(name) || (arguments == 1 && _Pops.Contains(name))) return ScriptCommandCostEnum.Element;
            return ScriptCommandCostEnum.Value;
        }

        #endregion

        #region Private-Methods

        private static HashSet<string> Names(string names)
        {
            return new HashSet<string>(names.Split(' '), StringComparer.Ordinal);
        }

        private static Dictionary<string, ScriptKeyLayoutEnum> Create()
        {
            Dictionary<string, ScriptKeyLayoutEnum> layouts = new Dictionary<string, ScriptKeyLayoutEnum>(StringComparer.Ordinal);
            Add(layouts, ScriptKeyLayoutEnum.None, "PING ECHO TIME PUBLISH");
            Add(layouts, ScriptKeyLayoutEnum.First,
                "GET SET SETNX SETEX PSETEX GETSET GETDEL GETEX APPEND STRLEN INCR INCRBY INCRBYFLOAT DECR DECRBY GETRANGE SUBSTR"
                + " EXPIRE PEXPIRE EXPIREAT PEXPIREAT TTL PTTL EXPIRETIME PEXPIRETIME PERSIST TYPE DUMP"
                + " GETBIT BITCOUNT BITPOS BITFIELD_RO PFADD"
                + " HGET HSET HSETNX HMGET HMSET HGETALL HKEYS HVALS HLEN HEXISTS HDEL HINCRBY HINCRBYFLOAT HSTRLEN HRANDFIELD HSCAN"
                + " HEXPIRE HPEXPIRE HEXPIREAT HPEXPIREAT HTTL HPTTL HEXPIRETIME HPEXPIRETIME HPERSIST HGETDEL HGETEX HSETEX"
                + " LPUSH RPUSH LPUSHX RPUSHX LPOP RPOP LLEN LRANGE LINDEX LSET LREM LTRIM LINSERT LPOS"
                + " SADD SREM SISMEMBER SMISMEMBER SMEMBERS SCARD SPOP SRANDMEMBER SSCAN"
                + " ZADD ZREM ZSCORE ZMSCORE ZCARD ZCOUNT ZLEXCOUNT ZINCRBY ZRANK ZREVRANK ZRANGE ZREVRANGE ZRANGEBYSCORE ZREVRANGEBYSCORE"
                + " ZRANGEBYLEX ZREVRANGEBYLEX ZREMRANGEBYSCORE ZREMRANGEBYRANK ZREMRANGEBYLEX ZPOPMIN ZPOPMAX ZRANDMEMBER ZSCAN"
                + " GEOADD GEOPOS GEODIST GEOHASH GEOSEARCH"
                + " XADD XLEN XRANGE XREVRANGE XDEL XTRIM XACK XPENDING XCLAIM XAUTOCLAIM");
            Add(layouts, ScriptKeyLayoutEnum.FirstTwo, "LMOVE RPOPLPUSH SMOVE ZRANGESTORE GEOSEARCHSTORE");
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
