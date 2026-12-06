namespace Test.Shared
{
    using System;
    using System.Net.Sockets;
    using System.Threading.Tasks;
    using StackExchange.Redis;

    /// <summary>
    /// The pinned reference Redis (docker/compose.test.yaml, port 6391; override with PEPPERX_TEST_REDIS).
    /// Suites that compare PepperX with Redis skip their differential cases when it is not reachable.
    /// </summary>
    public static class RedisReference
    {
        private static readonly Lazy<bool> _Reachable = new Lazy<bool>(() => Probe(Endpoint));
        private static readonly object _Lock = new object();
        private static ConnectionMultiplexer? _Shared;

        /// <summary>
        /// Endpoint, host:port.
        /// </summary>
        public static string Endpoint => Environment.GetEnvironmentVariable("PEPPERX_TEST_REDIS") ?? "127.0.0.1:6391";

        /// <summary>
        /// Why differential cases skip when Redis is not reachable.
        /// </summary>
        public static string SkipReason => "No Redis at " + Endpoint + " (start it with docker compose -f docker/compose.test.yaml up -d --wait)";

        /// <summary>
        /// Whether the reference Redis answers.
        /// </summary>
        /// <returns>True when reachable.</returns>
        public static bool IsAvailable()
        {
            return _Reachable.Value;
        }

        /// <summary>
        /// A shared connection to the reference Redis.
        /// </summary>
        /// <returns>Connection.</returns>
        public static ConnectionMultiplexer Shared()
        {
            lock (_Lock)
            {
                if (_Shared == null || !_Shared.IsConnected)
                {
                    ConfigurationOptions options = ConfigurationOptions.Parse(Endpoint);
                    options.AbortOnConnectFail = false;
                    options.ConnectTimeout = 15000;
                    options.SyncTimeout = 60000;
                    options.AsyncTimeout = 60000;
                    options.AllowAdmin = true;
                    _Shared = ConnectionMultiplexer.Connect(options);
                }
                return _Shared;
            }
        }

        /// <summary>
        /// Database 15 of the reference Redis, used for scratch keys by the algorithm vectors.
        /// </summary>
        /// <returns>Database.</returns>
        public static IDatabase Scratch()
        {
            return Shared().GetDatabase(15);
        }

        private static bool Probe(string endpoint)
        {
            try
            {
                string[] parts = endpoint.Split(':');
                using (TcpClient client = new TcpClient())
                {
                    Task connect = client.ConnectAsync(parts[0], Int32.Parse(parts[1]));
                    return connect.Wait(TimeSpan.FromSeconds(2)) && client.Connected;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
