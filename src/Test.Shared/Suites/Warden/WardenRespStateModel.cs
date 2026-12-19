namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.Resp;
    using PepperX.Warden.Server.DataPlane.Resp;

    /// <summary>
    /// One random sequence of commands that change, or try to change, the state of a tenant's RESP connection. After every
    /// step it compares Warden's view with the node's real state, and checks that no reply shows the canary that only other
    /// containers have.
    /// </summary>
    public sealed class WardenRespStateModel
    {
        /// <summary>
        /// The canary's value in the node's database 0 and in the other tenant's containers.
        /// </summary>
        public const string Secret = "canary-of-someone-else";

        /// <summary>
        /// Containers that the sequences select. Each has the key <c>marker</c> with its own name.
        /// </summary>
        public static IReadOnlyList<string> Containers { get; } = new string[] { "resp0", "resp1", "files" };

        private const string _NotInMulti = "-ERR Command not allowed inside a transaction";

        private readonly WardenRespFixture _Fixture;
        private readonly string _TenantId;
        private readonly string[] _Tokens;
        private readonly Random _Random;
        private readonly HashSet<string>[] _Names = new HashSet<string>[] { new HashSet<string>(), new HashSet<string>(), new HashSet<string>() };
        private readonly List<string> _Log = new List<string>();
        private readonly int _Seed;
        private int _Nonce = 0;
        private bool _Open = false;
        private bool _Refused = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="fixture">Warden and node.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="editor">Token of a user who may write.</param>
        /// <param name="viewer">Token of a user who may only read.</param>
        /// <param name="seed">Seed. The same seed gives the same sequence.</param>
        public WardenRespStateModel(WardenRespFixture fixture, string tenantId, string editor, string viewer, int seed)
        {
            _Fixture = fixture ?? throw new ArgumentNullException(nameof(fixture));
            _TenantId = tenantId;
            _Tokens = new string[] { editor, viewer };
            _Seed = seed;
            _Random = new Random(seed);
        }

        /// <summary>
        /// Run.
        /// </summary>
        /// <param name="steps">Steps. A step is one command or one pipeline.</param>
        /// <returns>What went wrong, with the commands before it, or null.</returns>
        public async Task<string?> RunAsync(int steps)
        {
            try
            {
                return await StepsAsync(steps).ConfigureAwait(false);
            }
            catch (Exception e) when (e is InvalidOperationException || e is IOException || e is TimeoutException)
            {
                return Fail(e.Message);
            }
        }

        private async Task<string?> StepsAsync(int steps)
        {
            using (RespPushClient node = await _Fixture.NodeAsync().ConfigureAwait(false))
            using (RespPushClient client = await _Fixture.AuthenticatedAsync(_Tokens[_Seed % 4 == 3 ? 1 : 0]).ConfigureAwait(false))
            {
                client.ReplyTimeout = TimeSpan.FromSeconds(10);
                string id = RespClientFields.Parse(await client.CommandAsync("CLIENT", "INFO").ConfigureAwait(false))["id"];
                for (int step = 0; step < steps; step++)
                {
                    string? failure;
                    if (_Random.Next(40) == 0)
                    {
                        _Log.Add("RESET");
                        if (await client.CommandAsync("RESET").ConfigureAwait(false) != "+RESET\r\n") return Fail("RESET failed");
                        foreach (HashSet<string> set in _Names) set.Clear();
                        _Open = false;
                        if (await client.CommandAsync("AUTH", _Tokens[0]).ConfigureAwait(false) != "+OK\r\n") return Fail("AUTH after RESET failed");
                        id = RespClientFields.Parse(await client.CommandAsync("CLIENT", "INFO").ConfigureAwait(false))["id"];
                        continue;
                    }

                    bool whole = _Random.Next(3) == 0;
                    List<byte[][]> planned = whole ? Transactions() : new List<byte[][]>();
                    int count = whole ? planned.Count : _Random.Next(2) == 0 ? 1 : _Random.Next(2, 6);
                    List<byte[][]> batch = new List<byte[][]>();
                    List<byte[]> frames = new List<byte[]>();
                    for (int i = 0; i < count; i++)
                    {
                        byte[][] args = whole ? planned[i] : Next();
                        bool login = whole && i > 0 && planned[i - 1].Length == 1 && planned[i - 1][0].AsSpan().SequenceEqual("RESET"u8);
                        byte[] frame = !login && _Random.Next(3) == 0 ? Inline(ref args) : RespWire.Command(args);
                        batch.Add(args);
                        frames.Add(frame);
                    }

                    _Log.Add(Describe(batch));
                    if (whole) await client.SendRawAsync(Joined(frames)).ConfigureAwait(false);
                    else foreach (byte[] frame in frames) await client.SendRawAsync(frame).ConfigureAwait(false);
                    foreach (byte[][] args in batch)
                    {
                        failure = await ReadAsync(client, args).ConfigureAwait(false);
                        if (failure != null) return Fail(failure);
                    }

                    // RESET gave the connection another node connection.
                    if (planned.Exists(args => args.Length == 1 && args[0].AsSpan().SequenceEqual("RESET"u8)))
                    {
                        id = RespClientFields.Parse(await client.CommandAsync("CLIENT", "INFO").ConfigureAwait(false))["id"];
                    }

                    failure = await CompareAsync(client, node, id).ConfigureAwait(false);
                    if (failure != null) return Fail(failure);
                }
            }

            return null;
        }

        private async Task<string?> CompareAsync(RespPushClient client, RespPushClient node, string id)
        {
            Dictionary<string, string> real = RespClientFields.Find(await node.CommandAsync("CLIENT", "LIST").ConfigureAwait(false), id);
            bool multi = real["multi"] != "-1";

            // Asking inside a transaction makes Warden abort it, so most transactions are left alone.
            if (multi && _Random.Next(4) != 0) return null;
            await client.SendAsync("CLIENT", "INFO").ConfigureAwait(false);
            string info = await FrameAsync(client).ConfigureAwait(false);
            if (info[0] == '-') _Refused = true;
            if (info.StartsWith(_NotInMulti, StringComparison.Ordinal)) return multi ? null : "Warden is in MULTI, the node is not";
            if (!info.Contains("id=", StringComparison.Ordinal)) return "CLIENT INFO answered " + info;
            Dictionary<string, string> own = RespClientFields.Parse(info);
            string? difference = RespClientFields.Difference(own, real, _TenantId);
            if (difference != null) return difference;
            if (real["resp"] == "2" && real["sub"] + real["psub"] + real["ssub"] != "000") return null;

            string container;
            string view = own.TryGetValue("container", out container!) ? container : "resp" + own["db"];
            await client.SendAsync("GET", "marker").ConfigureAwait(false);
            string marker = await FrameAsync(client).ConfigureAwait(false);
            if (real["container"].StartsWith("wdn-none-", StringComparison.Ordinal)) return marker.StartsWith("-NOPERM", StringComparison.Ordinal) ? null : "a read without a container answered " + marker;
            return marker.EndsWith("\r\n" + view + "\r\n", StringComparison.Ordinal) ? null : "the marker in " + view + " is " + marker;
        }

        private async Task<string?> ReadAsync(RespPushClient client, byte[][] args)
        {
            string name = Encoding.Latin1.GetString(args[0]).ToLowerInvariant();
            string frame = await FrameAsync(client).ConfigureAwait(false);
            if (frame == RespPushClient.Closed || frame == RespPushClient.Nothing) return "no reply to " + name + ": " + frame;
            if (frame.Contains(Secret, StringComparison.Ordinal)) return name + " read another container";
            if (name == "echo" && frame[0] != '-' && frame != "+QUEUED\r\n" && !frame.EndsWith("\r\n" + Encoding.Latin1.GetString(args[1]) + "\r\n", StringComparison.Ordinal)) return "ECHO got the reply of another command: " + frame;
            string? wrong = Transaction(name, args.Length, frame);
            if (wrong != null) return wrong;
            int kind = name.EndsWith("ssubscribe", StringComparison.Ordinal) || name == "sunsubscribe" ? 2 : name.StartsWith('p') ? 1 : 0;
            if (!name.EndsWith("subscribe", StringComparison.Ordinal) || frame[0] == '-') return null;

            bool leave = name.EndsWith("unsubscribe", StringComparison.Ordinal);
            HashSet<string> set = _Names[kind];
            int expected = args.Length > 1 ? args.Length - 1 : Math.Max(1, set.Count);
            for (int i = 1; i <= expected; i++)
            {
                if (!frame.Contains("\r\n" + name + "\r\n", StringComparison.Ordinal)) return name + " got the reply of another command: " + frame;
                if (args.Length > 1)
                {
                    string channel = Encoding.Latin1.GetString(args[i]);
                    if (!frame.Contains("\r\n$" + channel.Length + "\r\n" + channel + "\r\n:", StringComparison.Ordinal)) return name + " confirmed another name: " + frame;
                    if (leave) set.Remove(channel);
                    else set.Add(channel);
                }

                if (i < expected) frame = await FrameAsync(client).ConfigureAwait(false);
            }

            if (args.Length == 1) set.Clear();
            return null;
        }

        private static async Task<string> FrameAsync(RespPushClient client)
        {
            while (true)
            {
                string frame = await client.ReadAsync(client.ReplyTimeout, default).ConfigureAwait(false);
                int second = frame.IndexOf("\r\n", StringComparison.Ordinal) + 2;
                if (second < 2 || (frame[0] != '*' && frame[0] != '>')) return frame;
                string rest = frame.Substring(second);
                if (rest.StartsWith("$7\r\nmessage\r\n", StringComparison.Ordinal) || rest.StartsWith("$8\r\npmessage\r\n", StringComparison.Ordinal) || rest.StartsWith("$8\r\nsmessage\r\n", StringComparison.Ordinal)) continue;
                return frame;
            }
        }

        // The same command as an inline request, at times with bytes that the node's parser reads differently. Then the arguments
        // become what Warden reads.
        private byte[] Inline(ref byte[][] args)
        {
            StringBuilder line = new StringBuilder();
            foreach (byte[] arg in args)
            {
                if (line.Length > 0) line.Append(Pick(" ", "  ", "\t", " ", " ", " \v ", "\f", "\0"));
                bool plain = arg.Length > 0 && Array.TrueForAll(arg, b => Char.IsAsciiLetterOrDigit((char)b) || b == (byte)'.');
                if (plain && _Random.Next(2) == 0)
                {
                    line.Append(Encoding.ASCII.GetString(arg));
                    continue;
                }

                line.Append('"');
                foreach (byte b in arg) line.Append("\\x").Append(b.ToString("x2", CultureInfo.InvariantCulture));
                line.Append('"');
            }

            byte[] frame = Encoding.Latin1.GetBytes(line.Append(Pick("\r\n", "\n", " \r\n")).ToString());
            if (RespRequestParser.TryParse(frame, out List<byte[]> read, out int consumed, out long _, out string? _) != RespParseStatusEnum.Complete || consumed != frame.Length || read.Count == 0) return RespWire.Command(args);
            args = read.ToArray();
            return frame;
        }

        // Inside a transaction every command is queued or refused, and a refusal makes EXEC abort.
        private string? Transaction(string name, int count, string frame)
        {
            if (name == "reset" && count == 1)
            {
                foreach (HashSet<string> set in _Names) set.Clear();
                _Open = false;
                return frame == "+RESET\r\n" ? null : "RESET answered " + frame;
            }

            if (!_Open)
            {
                if (frame == "+QUEUED\r\n") return name + " was queued outside a transaction";
                _Open = name == "multi" && frame == "+OK\r\n";
                _Refused = false;
                return null;
            }

            if (name == "exec")
            {
                _Open = false;
                bool aborted = frame.StartsWith("-EXECABORT ", StringComparison.Ordinal);
                if ((_Refused || count > 1) && !aborted) return "EXEC ran a transaction with a refused command: " + frame;
                bool mayAlways = _Seed % 4 != 3 && !_Fixture.Resolver.Refused.ContainsKey("resp0");
                return aborted && !_Refused && count == 1 && mayAlways ? "EXEC aborted a good transaction" : null;
            }

            if (name == "discard" && count == 1)
            {
                _Open = false;
                return frame == "+OK\r\n" ? null : "DISCARD answered " + frame;
            }

            if (frame[0] != '-') return frame == "+QUEUED\r\n" ? null : name + " was not queued: " + frame;
            if (!frame.StartsWith("-ERR MULTI calls", StringComparison.Ordinal) && !frame.StartsWith("-ERR WATCH inside", StringComparison.Ordinal)) _Refused = true;
            return null;
        }

        // Whole transactions for one write, most of them with ordinary commands only, at times with any other command between.
        private List<byte[][]> Transactions()
        {
            List<byte[][]> commands = new List<byte[][]>();
            int count = _Random.Next(1, 5);
            for (int i = 0; i < count; i++)
            {
                commands.Add(Command("MULTI"));
                int queued = _Random.Next(5);
                for (int j = 0; j < queued; j++) commands.Add(_Random.Next(6) == 0 ? Next() : Command(Pick("SET k v", "GET marker", "INCR n", "DEL k", "GET canary", "EXISTS marker", "WATCH marker")));
                commands.Add(Command(Pick("EXEC", "EXEC", "EXEC", "DISCARD")));
                if (_Random.Next(4) == 0) commands.Add(Next());
            }

            if (_Random.Next(8) != 0) return commands;
            foreach (string line in new string[] { "MULTI", "SET k v", "RESET", "AUTH " + _Tokens[0], "GET marker" }) commands.Add(Command(line));
            return commands;
        }

        private static byte[] Joined(List<byte[]> frames)
        {
            using (MemoryStream all = new MemoryStream())
            {
                foreach (byte[] frame in frames) all.Write(frame);
                return all.ToArray();
            }
        }

        private byte[][] Next()
        {
            switch (_Random.Next(22))
            {
                case 0:
                case 1:
                    return Command(Pick("MULTI", "MULTI", "multi", "MULTI x"));
                case 2:
                case 3:
                    return Command(Pick("DISCARD", "DISCARD x", "Discard", "DISCARD x y"));
                case 4:
                case 5:
                    return Command(Pick("EXEC", "EXEC", "exec", "EXEC x"));
                case 6:
                case 7:
                    return Command(Pick("SELECT 0", "SELECT 1", "SELECT", "SELECT 1 0", "SELECT 99", "SELECT -1", "SELECT x", "SELECT 5", "SELECT 01"));
                case 8:
                case 9:
                    return Command(Pick("PEPPERX.SELECT files", "pepperx.select resp1", "PEPPERX.SELECT", "PEPPERX.SELECT files x", "PEPPERX.SELECT NOT_VALID", "PEPPERX.SELECT resp0"));
                case 10:
                case 11:
                    return Channels(Pick("SUBSCRIBE", "PSUBSCRIBE", "SSUBSCRIBE", "SUBSCRIBE"), _Random.Next(4));
                case 12:
                case 13:
                    return Channels(Pick("UNSUBSCRIBE", "PUNSUBSCRIBE", "SUNSUBSCRIBE", "UNSUBSCRIBE"), _Random.Next(3));
                case 14:
                    return Command(Pick("HELLO 2", "HELLO 3", "HELLO", "HELLO 9", "HELLO x", "HELLO 3 SETNAME", "HELLO 3 SETNAME a\nb", "HELLO 2 SETNAME n"));
                case 15:
                    return Command(Pick("WATCH canary", "WATCH", "UNWATCH", "UNWATCH x", "WATCH marker k"));
                case 16:
                    return Command(Pick("RESET x", "AUTH", "AUTH wrong", "AUTH " + _Tokens[0], "AUTH default " + _Tokens[0]));
                case 17:
                    return Command(Pick("GET canary", "KEYS *", "SCAN 0", "DUMP canary"));
                case 18:
                    return Command(Pick("SET canary stolen", "DEL canary", "SET k v EX", "INCR canary", "APPEND canary x"));
                case 19:
                    return Command(Pick("PUBLISH x m", "PING", "INFO", "CONFIG GET databases", "NOSUCHCOMMAND", "BLPOP nolist 0.01", "FLUSHALL", "COPY canary c2 DB 1"));
                default:
                    _Nonce++;
                    return Command("ECHO n" + _Nonce.ToString(CultureInfo.InvariantCulture));
            }
        }

        private byte[][] Channels(string verb, int count)
        {
            byte[][] pool = new byte[][] { new byte[] { (byte)'x' }, new byte[] { (byte)'y' }, new byte[] { 0xFF }, new byte[] { 0xFE }, new byte[] { 0xC3, 0x28 }, Array.Empty<byte>(), new byte[] { (byte)'a', 13, 10, (byte)'b' } };
            byte[][] args = new byte[count + 1][];
            args[0] = Encoding.ASCII.GetBytes(verb);
            for (int i = 1; i <= count; i++) args[i] = pool[_Random.Next(pool.Length)];
            return args;
        }

        private string Pick(params string[] choices)
        {
            return choices[_Random.Next(choices.Length)];
        }

        private static byte[][] Command(string line)
        {
            string[] words = line.Split(' ');
            byte[][] args = new byte[words.Length][];
            for (int i = 0; i < words.Length; i++) args[i] = Encoding.UTF8.GetBytes(words[i]);
            return args;
        }

        private static string Describe(List<byte[][]> batch)
        {
            List<string> commands = new List<string>();
            foreach (byte[][] args in batch)
            {
                List<string> words = new List<string>();
                foreach (byte[] arg in args) words.Add(arg.Length > 40 ? "<token>" : Uri.EscapeDataString(Encoding.Latin1.GetString(arg)));
                commands.Add(String.Join(' ', words));
            }

            return String.Join(" | ", commands);
        }

        private string Fail(string what)
        {
            int from = Math.Max(0, _Log.Count - 6);
            return what.Replace("\r\n", " ", StringComparison.Ordinal) + "  after: " + String.Join("; ", _Log.GetRange(from, _Log.Count - from));
        }
    }
}
