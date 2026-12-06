namespace Test.Shared
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One structured value used by the data-type protocol tests: how to create it with a command, its envelope,
    /// and what reads of it return.
    /// </summary>
    public sealed class StructuredSample
    {
        #region Public-Members

        /// <summary>
        /// Value type name, as ValueTypeEnum and the envelope Type spell it.
        /// </summary>
        public string Type { get; }

        /// <summary>
        /// The type as the TYPE command spells it.
        /// </summary>
        public string RedisType { get; }

        /// <summary>
        /// Command and arguments after the key that create the value.
        /// </summary>
        public object[] Create { get; }

        /// <summary>
        /// The inner Value as compact JSON (what a read returns and a write accepts).
        /// </summary>
        public string ValueJson { get; }

        /// <summary>
        /// Member count.
        /// </summary>
        public long Count { get; }

        /// <summary>
        /// A command (after the key) that reads the whole value, and its reply as compact JSON.
        /// </summary>
        public object[] Read { get; }

        /// <summary>
        /// The expected reply of <see cref="Read"/>.
        /// </summary>
        public string ReadReplyJson { get; }

        /// <summary>
        /// The whole envelope to write.
        /// </summary>
        public string EnvelopeJson
        {
            get
            {
                return "{\"Type\":\"" + Type + "\",\"Value\":" + ValueJson + "}";
            }
        }

        /// <summary>
        /// Every sample, one per writable structured type.
        /// </summary>
        public static IReadOnlyList<StructuredSample> All
        {
            get
            {
                return _All;
            }
        }

        #endregion

        #region Private-Members

        private static readonly List<StructuredSample> _All = new List<StructuredSample>
        {
            new StructuredSample("Hash", "hash", new object[] { "HSET", "a", "1", "b", "two" }, "{\"a\":\"1\",\"b\":\"two\"}", 2, new object[] { "HGETALL" }, "{\"a\":\"1\",\"b\":\"two\"}"),
            new StructuredSample("List", "list", new object[] { "RPUSH", "x", "y", "x" }, "[\"x\",\"y\",\"x\"]", 3, new object[] { "LRANGE", "0", "-1" }, "[\"x\",\"y\",\"x\"]"),
            new StructuredSample("Set", "set", new object[] { "SADD", "a", "b" }, "[\"a\",\"b\"]", 2, new object[] { "SCARD" }, "2"),
            new StructuredSample("SortedSet", "zset", new object[] { "ZADD", "1", "a", "2.5", "b" }, "[{\"Member\":\"a\",\"Score\":1},{\"Member\":\"b\",\"Score\":2.5}]", 2, new object[] { "ZRANGE", "0", "-1", "WITHSCORES" }, "[[\"a\",1],[\"b\",2.5]]"),
            new StructuredSample("Stream", "stream", new object[] { "XADD", "1-1", "f", "v" }, "[{\"Id\":\"1-1\",\"Fields\":[\"f\",\"v\"]}]", 1, new object[] { "XRANGE", "-", "+" }, "[[\"1-1\",[\"f\",\"v\"]]]")
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="type">Type name.</param>
        /// <param name="redisType">TYPE reply.</param>
        /// <param name="create">Creating command after the key.</param>
        /// <param name="valueJson">Inner Value JSON.</param>
        /// <param name="count">Member count.</param>
        /// <param name="read">Reading command after the key.</param>
        /// <param name="readReplyJson">Its reply JSON.</param>
        public StructuredSample(string type, string redisType, object[] create, string valueJson, long count, object[] read, string readReplyJson)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
            RedisType = redisType ?? throw new ArgumentNullException(nameof(redisType));
            Create = create ?? throw new ArgumentNullException(nameof(create));
            ValueJson = valueJson ?? throw new ArgumentNullException(nameof(valueJson));
            Count = count;
            Read = read ?? throw new ArgumentNullException(nameof(read));
            ReadReplyJson = readReplyJson ?? throw new ArgumentNullException(nameof(readReplyJson));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the value at a key over REST <c>/command</c>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async System.Threading.Tasks.Task CreateAsync(string container, string key, System.Threading.CancellationToken ct)
        {
            object?[] rest = new object?[Create.Length - 1];
            Array.Copy(Create, 1, rest, 0, rest.Length);
            await DataTypeApi.CommandAsync(container, key, (string)Create[0], rest, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the value back with <see cref="Read"/> over REST <c>/command</c>, as compact JSON.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Reply JSON.</returns>
        public async System.Threading.Tasks.Task<string> ReadAsync(string container, string key, System.Threading.CancellationToken ct)
        {
            object?[] rest = new object?[Read.Length - 1];
            Array.Copy(Read, 1, rest, 0, rest.Length);
            System.Text.Json.JsonElement reply = await DataTypeApi.ReplyAsync(container, key, (string)Read[0], rest, ct).ConfigureAwait(false);
            return reply.GetRawText();
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Type;
        }

        #endregion
    }
}
