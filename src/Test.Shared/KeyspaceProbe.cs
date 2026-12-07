namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Captures the keyspace notifications a PepperX node publishes (D19). <see cref="StartAsync"/> sets
    /// <c>notify-keyspace-events</c> on the node (never on the shared Redis), subscribes to
    /// <c>__key*@&lt;db&gt;__:*</c>, and selects the database on a command connection; <see cref="RunAsync"/> runs one
    /// command and returns the events it caused as <c>KS &lt;key&gt; &lt;event&gt;</c> and
    /// <c>KE &lt;event&gt; &lt;key&gt;</c> lines. Notifications are delivered after the command, so a sentinel write
    /// (whose own events are dropped) marks the end of a command's events when the flags notify string writes;
    /// otherwise events are collected until the stream is quiet. Dispose restores the flags to empty.
    /// </summary>
    public sealed class KeyspaceProbe : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The command connection.
        /// </summary>
        public RespPushClient Commands { get; }

        /// <summary>
        /// The subscriber connection.
        /// </summary>
        public RespPushClient Subscriber { get; }

        /// <summary>
        /// The database the probe watches.
        /// </summary>
        public int Database { get; }

        /// <summary>
        /// How long the stream must stay quiet to end a command's events when no sentinel is used. Default 400 ms.
        /// </summary>
        public TimeSpan QuietWindow { get; set; } = TimeSpan.FromMilliseconds(400);

        #endregion

        #region Private-Members

        private readonly RespPushClient _Admin;
        private readonly bool _Sentinel;
        private readonly string _SentinelKey = "ksn-sentinel-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        private int _Marks;

        #endregion

        #region Constructors-and-Factories

        private KeyspaceProbe(RespPushClient admin, RespPushClient commands, RespPushClient subscriber, int database, bool sentinel)
        {
            _Admin = admin;
            Commands = commands;
            Subscriber = subscriber;
            Database = database;
            _Sentinel = sentinel;
        }

        /// <summary>
        /// Run a body against a fresh Memory server, then a fresh Durable server when PostgreSQL is available, each
        /// with only RESP enabled (for suites that are not retargeted per mode).
        /// </summary>
        /// <param name="body">Body, given the server's RESP port.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task OnBothTargetsAsync(Func<int, CancellationToken, Task> body, CancellationToken token)
        {
            List<TestTargetEnum> targets = new List<TestTargetEnum> { TestTargetEnum.Memory };
            if (PostgresTestFixture.IsAvailable()) targets.Add(TestTargetEnum.Durable);
            foreach (TestTargetEnum target in targets)
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(target, false, true, false, false, null, token).ConfigureAwait(false))
                {
                    try
                    {
                        await body(server.RespPort, token).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        throw new InvalidOperationException(target + ": " + e.Message, e);
                    }
                }
            }
        }

        /// <summary>
        /// Set the flags and subscribe.
        /// </summary>
        /// <param name="port">The node's RESP port.</param>
        /// <param name="database">Database to watch.</param>
        /// <param name="flags">notify-keyspace-events value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Probe.</returns>
        public static async Task<KeyspaceProbe> StartAsync(int port, int database, string flags, CancellationToken token)
        {
            RespPushClient admin = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            RespPushClient commands = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            RespPushClient subscriber = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            string reply = await admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", flags).ConfigureAwait(false);
            if (reply != "+OK\r\n") throw new InvalidOperationException("CONFIG SET notify-keyspace-events " + flags + ": " + reply);
            string db = database.ToString(CultureInfo.InvariantCulture);
            await commands.CommandAsync("SELECT", db).ConfigureAwait(false);
            await subscriber.CommandAsync("PSUBSCRIBE", "__key*@" + db + "__:*").ConfigureAwait(false);
            bool sentinel = flags.IndexOf('K') >= 0 && flags.IndexOf('E') >= 0 && (flags.IndexOf('A') >= 0 || flags.IndexOf('$') >= 0);
            return new KeyspaceProbe(admin, commands, subscriber, database, sentinel);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a command and return the events it caused.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Events.</returns>
        public async Task<List<string>> RunAsync(params string[] args)
        {
            await Commands.CommandAsync(args).ConfigureAwait(false);
            return await EventsAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Run a command given as bytes and return the events it caused.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Events.</returns>
        public async Task<List<string>> RunAsync(byte[][] args)
        {
            await Commands.CommandAsync(args).ConfigureAwait(false);
            return await EventsAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// The events published since the last call (after an action on another connection or protocol).
        /// </summary>
        /// <returns>Events.</returns>
        public async Task<List<string>> EventsAsync()
        {
            List<string> events = new List<string>();
            if (_Sentinel)
            {
                string mark = (++_Marks).ToString(CultureInfo.InvariantCulture);
                await Commands.CommandAsync("SET", _SentinelKey, mark).ConfigureAwait(false);
                DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
                while (DateTime.UtcNow < until)
                {
                    string frame = await Subscriber.ReadAsync(until - DateTime.UtcNow, CancellationToken.None).ConfigureAwait(false);
                    if (frame == RespPushClient.Nothing || frame == RespPushClient.Closed) break;
                    string? line = Describe(frame);
                    if (line == null) continue;
                    if (line.StartsWith("KE ", StringComparison.Ordinal) && line.EndsWith(" " + _SentinelKey, StringComparison.Ordinal))
                    {
                        if (line == "KE set " + _SentinelKey) break;
                        continue;
                    }
                    if (line.StartsWith("KS " + _SentinelKey + " ", StringComparison.Ordinal)) continue;
                    events.Add(line);
                }
                return events;
            }

            foreach (string frame in await Subscriber.DrainAsync(QuietWindow).ConfigureAwait(false))
            {
                string? line = Describe(frame);
                if (line != null) events.Add(line);
            }
            return events;
        }

        /// <summary>
        /// Wait until an event line arrives (expiry, eviction, the sweeper) and return the lines seen so far.
        /// </summary>
        /// <param name="line">The line to wait for.</param>
        /// <param name="timeout">Longest wait.</param>
        /// <returns>Lines seen, ending with the awaited one when it arrived.</returns>
        public async Task<List<string>> WaitForAsync(string line, TimeSpan timeout)
        {
            List<string> seen = new List<string>();
            DateTime until = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < until)
            {
                string frame = await Subscriber.ReadAsync(until - DateTime.UtcNow, CancellationToken.None).ConfigureAwait(false);
                if (frame == RespPushClient.Nothing || frame == RespPushClient.Closed) break;
                string? described = Describe(frame);
                if (described == null) continue;
                seen.Add(described);
                if (described == line) break;
            }
            return seen;
        }

        /// <summary>
        /// A pmessage frame as an event line, or null for any other frame.
        /// </summary>
        /// <param name="frame">Wire text.</param>
        /// <returns>Line.</returns>
        public static string? Describe(string frame)
        {
            List<string> parts = Bulks(frame);
            if (parts.Count != 4 || parts[0] != "pmessage") return null;
            string channel = parts[2];
            int at = channel.IndexOf("__:", StringComparison.Ordinal);
            if (at < 0) return null;
            string rest = channel.Substring(at + 3);
            if (channel.StartsWith("__keyspace@", StringComparison.Ordinal)) return "KS " + rest + " " + parts[3];
            if (channel.StartsWith("__keyevent@", StringComparison.Ordinal)) return "KE " + rest + " " + parts[3];
            return null;
        }

        /// <summary>
        /// Restore the flags to empty and close the connections.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            try
            {
                await _Admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "").ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The node may be stopping.
            }
            _Admin.Dispose();
            Commands.Dispose();
            Subscriber.Dispose();
        }

        #endregion

        #region Private-Methods

        private static List<string> Bulks(string wire)
        {
            List<string> items = new List<string>();
            int pos = 0;
            while (pos < wire.Length)
            {
                int eol = wire.IndexOf("\r\n", pos, StringComparison.Ordinal);
                if (eol < 0) break;
                string header = wire.Substring(pos, eol - pos);
                pos = eol + 2;
                if (header.Length > 1 && header[0] == '$')
                {
                    int len = Int32.Parse(header.Substring(1), CultureInfo.InvariantCulture);
                    if (len < 0) continue;
                    items.Add(Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(wire.Substring(pos, len))));
                    pos += len + 2;
                }
            }
            return items;
        }

        #endregion
    }
}
