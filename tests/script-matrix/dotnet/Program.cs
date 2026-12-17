namespace ScriptMatrix
{
    using System;
    using System.Threading.Tasks;
    using StackExchange.Redis;

    /// <summary>
    /// StackExchange.Redis scripts and DistributedLock.Redis against one address, or two nodes with <c>--peer</c>.
    /// Arguments: <c>--host H --port P --peer H:P --db N</c>; credentials in PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Run every check.
        /// </summary>
        /// <param name="args">Command-line arguments.</param>
        /// <returns>0 when every check passed, otherwise 1.</returns>
        public static async Task<int> Main(string[] args)
        {
            string address = Option(args, "--host", "127.0.0.1") + ":" + Option(args, "--port", "6379");
            string peer = Option(args, "--peer", address);
            int database = Int32.Parse(Option(args, "--db", "0"));
            CheckRunner runner = new CheckRunner();

            using (ConnectionMultiplexer first = await ConnectAsync(address, database).ConfigureAwait(false))
            using (ConnectionMultiplexer second = await ConnectAsync(peer, database).ConfigureAwait(false))
            {
                await new ScriptChecks(first, second).RunAsync(runner).ConfigureAwait(false);
                await new LockChecks(first, second).RunAsync(runner).ConfigureAwait(false);
            }

            Console.WriteLine(runner.Passed + " passed, " + runner.Failed + " failed");
            return runner.Failed == 0 ? 0 : 1;
        }

        private static string Option(string[] args, string name, string fallback)
        {
            int at = Array.IndexOf(args, name);
            return at < 0 ? fallback : args[at + 1];
        }

        private static Task<ConnectionMultiplexer> ConnectAsync(string address, int database)
        {
            ConfigurationOptions options = ConfigurationOptions.Parse(address);
            options.DefaultDatabase = database;
            options.User = Environment.GetEnvironmentVariable("PEPPERX_RESP_USER");
            options.Password = Environment.GetEnvironmentVariable("PEPPERX_RESP_PASSWORD");
            options.AllowAdmin = true; // SCRIPT FLUSH
            options.AsyncTimeout = 20000;
            options.SyncTimeout = 20000;
            options.ConnectTimeout = 20000;
            return ConnectionMultiplexer.ConnectAsync(options);
        }
    }
}
