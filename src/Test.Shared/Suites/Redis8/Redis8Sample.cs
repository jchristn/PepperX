namespace Test.Shared.Suites.Redis8
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One value of a Redis 8 type used by the protocol tests: the commands (after the key) that create it, a command
    /// that reads it, its envelope type, and its <c>TYPE</c> reply.
    /// </summary>
    internal sealed class Redis8Sample
    {
        #region Internal-Members

        /// <summary>
        /// Envelope type (the value type name).
        /// </summary>
        internal string Type { get; }

        /// <summary>
        /// <c>TYPE</c> reply.
        /// </summary>
        internal string RedisType { get; }

        /// <summary>
        /// Creating commands, each the command name and its arguments after the key.
        /// </summary>
        internal List<object[]> Create { get; }

        /// <summary>
        /// Reading command, the command name and its arguments after the key.
        /// </summary>
        internal object[] Read { get; }

        /// <summary>
        /// Every Redis 8 type.
        /// </summary>
        internal static List<Redis8Sample> All
        {
            get
            {
                return new List<Redis8Sample>
                {
                    Json(),
                    Bloom(),
                    new Redis8Sample("CuckooFilter", "MBbloomCF", new object[] { "CF.INSERT", "ITEMS", "a", "b", "a" }, new object[] { "CF.INFO" }),
                    new Redis8Sample("CountMinSketch", "CMSk-TYPE", new object[] { "CMS.INITBYDIM", 10, 3 }, new object[] { "CMS.QUERY", "a", "b", "z" }, new object[] { "CMS.INCRBY", "a", 3, "b", 1 }),
                    new Redis8Sample("TopK", "TopK-TYPE", new object[] { "TOPK.RESERVE", 3 }, new object[] { "TOPK.LIST", "WITHCOUNT" }, new object[] { "TOPK.ADD", "a", "b", "a" }),
                    new Redis8Sample("TDigest", "TDIS-TYPE", new object[] { "TDIGEST.CREATE", "COMPRESSION", 50 }, new object[] { "TDIGEST.QUANTILE", 0, 0.5, 1 }, new object[] { "TDIGEST.ADD", 1, 2, 3, 4.5 }),
                    new Redis8Sample("TimeSeries", "TSDB-TYPE", new object[] { "TS.CREATE", "RETENTION", 0, "LABELS", "kind", "sample" }, new object[] { "TS.RANGE", "-", "+" }, new object[] { "TS.ADD", 1000, 1.5 }, new object[] { "TS.ADD", 2000, -2 }),
                    new Redis8Sample("VectorSet", "vectorset", new object[] { "VADD", "VALUES", 2, 1, 0, "a", "NOQUANT", "SETATTR", "{\"n\":1}" }, new object[] { "VSIM", "VALUES", 2, 1, 0, "WITHSCORES", "TRUTH" }, new object[] { "VADD", "VALUES", 2, 0, 1, "b", "NOQUANT" })
                };
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal Redis8Sample(string type, string redisType, object[] first, object[] read, params object[][] more)
        {
            Type = type;
            RedisType = redisType;
            Create = new List<object[]> { first };
            Create.AddRange(more);
            Read = read;
        }

        /// <summary>
        /// The JSON sample.
        /// </summary>
        internal static Redis8Sample Json()
        {
            return new Redis8Sample("Json", "ReJSON-RL", new object[] { "JSON.SET", "$", "{\"a\":[1,\"x\"],\"b\":{\"c\":true,\"d\":null}}" }, new object[] { "JSON.GET" });
        }

        /// <summary>
        /// The Bloom sample.
        /// </summary>
        internal static Redis8Sample Bloom()
        {
            return new Redis8Sample("BloomFilter", "MBbloom--", new object[] { "BF.RESERVE", 0.01, 100 }, new object[] { "BF.MEXISTS", "a", "b", "z" }, new object[] { "BF.MADD", "a", "b" });
        }

        /// <summary>
        /// The sample of a value type.
        /// </summary>
        internal static Redis8Sample For(string type)
        {
            foreach (Redis8Sample s in All)
            {
                if (s.Type == type) return s;
            }
            throw new ArgumentException("No sample for " + type + ".", nameof(type));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Create the value at a key over REST <c>/command</c>.
        /// </summary>
        internal async Task CreateAsync(string container, string key, CancellationToken ct)
        {
            foreach (object[] command in Create)
            {
                await DataTypeApi.CommandAsync(container, key, (string)command[0], Tail(command), ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the value with <see cref="Read"/> over REST <c>/command</c>, as compact JSON.
        /// </summary>
        internal async Task<string> ReadAsync(string container, string key, CancellationToken ct)
        {
            JsonElement reply = await DataTypeApi.ReplyAsync(container, key, (string)Read[0], Tail(Read), ct).ConfigureAwait(false);
            return reply.GetRawText();
        }

        /// <summary>
        /// The arguments of a command as RESP strings, with the key inserted after the name.
        /// </summary>
        internal static string[] RespArgs(object[] command, string key)
        {
            List<string> args = new List<string> { (string)command[0], key };
            for (int i = 1; i < command.Length; i++) args.Add(Convert.ToString(command[i], CultureInfo.InvariantCulture) ?? String.Empty);
            return args.ToArray();
        }

        /// <summary>
        /// The arguments after the command name.
        /// </summary>
        internal static object?[] Tail(object[] command)
        {
            object?[] rest = new object?[command.Length - 1];
            Array.Copy(command, 1, rest, 0, rest.Length);
            return rest;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Type;
        }

        #endregion
    }
}
