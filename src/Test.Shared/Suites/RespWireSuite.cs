namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Resp;
    using PepperX.Server.Api.Resp;
    using Touchstone.Core;

    /// <summary>
    /// The RESP request parsers and listener: PepperX's stateless parser (shared with Warden's RESP proxy),
    /// RedisRespServer's incremental reader with the framing PepperX configures its listener with, and the listener
    /// itself over the wire (docs/REDIS_PERFORMANCE_COMPARISON.md P1, PF17.3): multibulk and inline parsing, partial and
    /// split frames, protocol errors, deep pipelines, and large values arriving over many reads.
    /// </summary>
    public static class RespWireSuite
    {
        private const string Suite = "RespWire";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                Suite,
                "RESP request parser and listener",
                new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(Suite, "ParseMultiBulk", "A multibulk request parses to its arguments and reports the bytes it used", ct =>
                    {
                        byte[] wire = Encoding.ASCII.GetBytes("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$0\r\n\r\n*1\r\n$4\r\nPING\r\n");
                        RespParseStatusEnum status = RespRequestParser.TryParse(wire, out List<byte[]> args, out int consumed, out long _, out string? error);
                        Check.Equal(RespParseStatusEnum.Complete, status, "status");
                        Check.True(error == null, "no error");
                        Check.Equal(3, args.Count, "argument count");
                        Check.Equal("SET", Encoding.ASCII.GetString(args[0]), "command");
                        Check.Equal("k", Encoding.ASCII.GetString(args[1]), "key");
                        Check.Equal(0, args[2].Length, "empty value");
                        Check.Equal(26, consumed, "consumed stops at the first request");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ParseBinary", "Bulk strings carry any byte, including CR, LF, and zero", ct =>
                    {
                        byte[] value = new byte[256];
                        for (int i = 0; i < value.Length; i++) value[i] = (byte)i;
                        byte[] wire = Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("k"), value);
                        Check.Equal(RespParseStatusEnum.Complete, RespRequestParser.TryParse(wire, out List<byte[]> args, out int consumed, out long _, out string? _), "status");
                        Check.Equal(wire.Length, consumed, "consumed");
                        Check.True(((ReadOnlySpan<byte>)args[2]).SequenceEqual(value), "binary value round-trips");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ParseEveryPrefix", "Every strict prefix of a request is incomplete, and a bulk length gives a lower bound on what is needed", ct =>
                    {
                        byte[] wire = Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("key"), new byte[100]);
                        for (int n = 0; n < wire.Length; n++)
                        {
                            RespParseStatusEnum status = RespRequestParser.TryParse(new ReadOnlySpan<byte>(wire, 0, n), out List<byte[]> _, out int _, out long needed, out string? error);
                            Check.Equal(RespParseStatusEnum.Incomplete, status, "prefix of " + n + " bytes (" + error + ")");
                            if (needed > 0) Check.True(needed > n && needed <= wire.Length, "needed after " + n + " bytes is " + needed);
                        }
                        Check.Equal(RespParseStatusEnum.Complete, RespRequestParser.TryParse(wire, out List<byte[]> _, out int _, out long _, out string? _), "whole");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ParseInline", "Inline requests split on whitespace with Redis's quoting rules", ct =>
                    {
                        Inline("PING\r\n", "PING");
                        Inline("PING\n", "PING");
                        Inline("  SET   k  v \r\n", "SET", "k", "v");
                        Inline("SET k \"a b\\n\\x41\"\r\n", "SET", "k", "a b\nA");
                        Inline("SET k 'it\\'s'\r\n", "SET", "k", "it's");
                        Inline("\r\n");
                        RespParseStatusEnum status = RespRequestParser.TryParse(Encoding.ASCII.GetBytes("SET k \"open\r\n"), out List<byte[]> _, out int _, out long _, out string? error);
                        Check.Equal(RespParseStatusEnum.Error, status, "unbalanced quotes");
                        Check.Equal("Protocol error: unbalanced quotes in request", error, "error text");
                        Check.Equal(RespParseStatusEnum.Incomplete, RespRequestParser.TryParse(Encoding.ASCII.GetBytes("PIN"), out List<byte[]> _, out int _, out long _, out string? _), "no line end yet");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ParseErrors", "Malformed lengths and missing prefixes are protocol errors with Redis's wording", ct =>
                    {
                        ParseError("*x\r\n", "Protocol error: invalid multibulk length");
                        ParseError("*1\r\n+PING\r\n", "Protocol error: expected '$', got '+'");
                        ParseError("*1\r\n$-5\r\n", "Protocol error: invalid bulk length");
                        ParseError("*1\r\n$4\r\nPINGxx", "Protocol error: invalid bulk length");
                        ParseError("*1\n", "Protocol error: invalid multibulk length");
                        RespParseStatusEnum status = RespRequestParser.TryParse(Encoding.ASCII.GetBytes("*0\r\n"), out List<byte[]> args, out int consumed, out long _, out string? _);
                        Check.Equal(RespParseStatusEnum.Complete, status, "*0 is an empty request");
                        Check.Equal(0, args.Count, "no arguments");
                        Check.Equal(4, consumed, "consumed");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "InlineOverTheWire", "A node answers inline commands, as redis-benchmark's PING_INLINE and telnet send them", async ct =>
                    {
                        await using RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct);
                        using TcpClient tcp = new TcpClient();
                        await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                        NetworkStream stream = tcp.GetStream();
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("PING\r\nSET greeting \"hello world\"\r\nGET greeting\r\n"), ct);
                        string replies = await ReadUntilAsync(stream, "hello world\r\n", ct);
                        Check.Equal("+PONG\r\n+OK\r\n$11\r\nhello world\r\n", replies, "inline replies");
                    }),

                    new TestCaseDescriptor(Suite, "DeepPipeline", "10,000 pipelined commands in one write are answered in order", async ct =>
                    {
                        await using RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct);
                        using RawResp client = await MemoryRespServer.ConnectAsync(server, ct);
                        List<byte[][]> commands = new List<byte[][]>();
                        for (int i = 0; i < 10000; i++) commands.Add(new byte[][] { Encoding.ASCII.GetBytes("INCR"), Encoding.ASCII.GetBytes("counter") });
                        await client.SendPipelineAsync(commands);
                        for (int i = 1; i <= 10000; i++) Check.Equal(":" + i + "\r\n", await client.ReadAsync(), "reply " + i);
                    }),

                    new TestCaseDescriptor(Suite, "LargeValueSplit", "A 4 MiB value sent in small writes arrives intact", async ct =>
                    {
                        await using RestTestServer server = await MemoryRespServer.StartAsync(256L * 1024 * 1024, "noeviction", ct);
                        byte[] value = new byte[4 * 1024 * 1024];
                        new Random(7).NextBytes(value);
                        byte[] frame = Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("big"), value);
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                            tcp.NoDelay = true;
                            NetworkStream stream = tcp.GetStream();
                            for (int offset = 0; offset < frame.Length; offset += 3001)
                            {
                                await stream.WriteAsync(frame.AsMemory(offset, Math.Min(3001, frame.Length - offset)), ct);
                            }
                            Check.Equal("+OK\r\n", await ReadUntilAsync(stream, "\r\n", ct), "SET reply");
                        }
                        using RawResp client = await MemoryRespServer.ConnectAsync(server, ct);
                        Check.Equal(":" + value.Length + "\r\n", await client.CommandAsync("STRLEN", "big"), "length");
                        string range = await client.CommandAsync("GETRANGE", "big", "1000000", "1000003");
                        Check.Equal("$4\r\n" + Encoding.Latin1.GetString(value, 1000000, 4) + "\r\n", range, "bytes in the middle");
                    }),

                    new TestCaseDescriptor(Suite, "ReaderSplitReads", "The incremental reader gives the same requests as the parser however the bytes are split, directly received or buffered", ct =>
                    {
                        byte[] big = Pattern(100000, 3);
                        byte[] wire = Concat(
                            Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("k"), big),
                            Frame(Encoding.ASCII.GetBytes("PING")),
                            Encoding.ASCII.GetBytes("*0\r\n"),
                            Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("e"), Array.Empty<byte>()),
                            Encoding.ASCII.GetBytes("PING inline\r\n"),
                            Frame(Encoding.ASCII.GetBytes("APPEND"), Encoding.ASCII.GetBytes("k"), Pattern(8193, 5)));
                        List<List<byte[]>> expected = ParseAll(wire);
                        Check.Equal(5, expected.Count, "requests in the pipeline (*0 is empty and dropped)");
                        foreach (int chunk in new int[] { 1, 2, 3, 7, 13, 1024, 8191, 8192, 8193, 65536, wire.Length })
                        {
                            foreach (bool direct in new bool[] { false, true })
                            {
                                List<List<byte[]>> got = ReadAll(wire, chunk, direct, out long total, out string? error);
                                string label = "chunk " + chunk + (direct ? " direct" : " buffered");
                                Check.True(error == null, label + ": no error (" + error + ")");
                                SameRequests(expected, got, label);
                                Check.Equal((long)wire.Length, total, label + ": request bytes add up to the wire");
                            }
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ReaderBoundaries", "Bulk strings at and around the receive buffer, direct-read, segment, and 1 MiB boundaries arrive intact", ct =>
                    {
                        int[] sizes = new int[] { 0, 1, 8191, 8192, 8193, 16383, 16384, 16385, 65535, 65536, 65537, 1048575, 1048576, 1048577, 2 * 1048576 + 3 };
                        foreach (int size in sizes)
                        {
                            byte[] value = Pattern(size, size);
                            byte[] wire = Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("key"), value);
                            foreach (int chunk in new int[] { 16384, 65536, 4096 + 17 })
                            {
                                foreach (bool direct in new bool[] { false, true })
                                {
                                    string label = size + " bytes, chunk " + chunk + (direct ? " direct" : " buffered");
                                    List<List<byte[]>> got = ReadAll(wire, chunk, direct, out long total, out string? error);
                                    Check.True(error == null, label + ": no error (" + error + ")");
                                    Check.Equal(1, got.Count, label + ": one request");
                                    Check.Equal(3, got[0].Count, label + ": three arguments");
                                    Check.True(((ReadOnlySpan<byte>)got[0][2]).SequenceEqual(value), label + ": value intact");
                                    Check.Equal((long)wire.Length, total, label + ": request bytes");
                                }
                            }
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ReaderMalformed", "Malformed lengths and terminators are protocol errors from the reader too, whole or split, with PepperX's framing", ct =>
                    {
                        ReaderError("*x\r\n", "Protocol error: invalid multibulk length");
                        ReaderError("*2000000\r\n", "Protocol error: invalid multibulk length");
                        ReaderError("*1\r\n+PING\r\n", "Protocol error: expected '$', got '+'");
                        ReaderError("*1\r\n$-5\r\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$-1\r\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$abc\r\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$\r\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$4\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$536870913\r\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$99999999999999999999\r\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$4\r\nPINGxx", "Protocol error: invalid bulk length");
                        ReaderError("*1\r\n$4\r\nPING\rx", "Protocol error: invalid bulk length");
                        ReaderError("*2\r\n$4\r\nECHO\r\n$1\r\nab\r\n", "Protocol error: invalid bulk length");
                        ReaderError("*1\n", "Protocol error: invalid multibulk length");

                        // Redis's line limit: a length line is an error only once 64 KiB of it is buffered without its end.
                        ReaderError("*1\r\n$" + new string('1', 65536), "Protocol error: too big bulk count string");
                        ReaderError("*" + new string('1', 65537), "Protocol error: too big mbulk count string");
                        List<List<byte[]>> waiting = ReadAll(Encoding.ASCII.GetBytes("*1\r\n$" + new string('1', 70)), 16384, true, out long _, out string? longLine);
                        Check.True(waiting.Count == 0 && longLine == null, "a 70-byte length line without its end waits for more");

                        // A bad terminator after a large payload received straight into its argument.
                        byte[] good = Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("k"), Pattern(1048576, 9));
                        good[good.Length - 2] = (byte)'x';
                        foreach (bool direct in new bool[] { false, true })
                        {
                            List<List<byte[]>> got = ReadAll(good, 65536, direct, out long _, out string? error);
                            Check.Equal(0, got.Count, "no request before the error");
                            Check.Equal("Protocol error: invalid bulk length", error, "error after a 1 MiB payload" + (direct ? " (direct)" : ""));
                        }

                        // Incomplete is not an error: a 1 MiB length with no payload yet keeps the reader waiting.
                        RedisResp.RespRequestReader reader = NewReader();
                        byte[] head = Encoding.ASCII.GetBytes("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$1048576\r\n");
                        Check.Equal(RedisResp.RespParseStatusEnum.Incomplete, reader.TryRead(head, out List<byte[]> none, out int used, out RedisResp.RespProtocolErrorEnum _), "length line only");
                        Check.True(none == null, "no arguments yet");
                        Check.Equal(head.Length, used, "the length lines are consumed");
                        Check.True(reader.HasPendingBulk && reader.PendingBulk.Length == 1048576, "the whole payload is pending");
                        Check.True(reader.InRequest, "in a request");
                        reader.Reset();
                        Check.False(reader.InRequest || reader.HasPendingBulk, "reset drops it");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "TakeOwnedArguments", "A stored value is the RESP argument itself, never a copy, only when the arguments own their arrays", ct =>
                    {
                        byte[] value = Pattern(100, 1);
                        byte[] whole = new byte[10];
                        List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>> { Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("k"), value, new ReadOnlyMemory<byte>(whole, 2, 5) };
                        CommandArguments owned = new CommandArguments(list, true);
                        CommandArguments shared = new CommandArguments(list);
                        Check.True(owned.OwnsArrays && !shared.OwnsArrays, "flag");
                        Check.True(ReferenceEquals(value, owned.Take(2)), "owned: the array itself");
                        Check.False(ReferenceEquals(value, shared.Take(2)), "not owned: a copy");
                        Check.True(((ReadOnlySpan<byte>)shared.Take(2)).SequenceEqual(value), "the copy is equal");
                        Check.Equal(5, owned.Take(3).Length, "a slice is copied even when owned");
                        Check.False(ReferenceEquals(value, owned.Bytes(2)), "Bytes always copies");
                        StringSetRequest request = (StringSetRequest)DataTypeCommandParser.Parse(list.GetRange(0, 3), true).Request;
                        Check.True(ReferenceEquals(value, request.Value), "SET takes the owned value");
                        request = (StringSetRequest)DataTypeCommandParser.Parse(list.GetRange(0, 3)).Request;
                        Check.False(ReferenceEquals(value, request.Value), "SET copies a value it does not own");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "LargeValuesPipelined", "Large values around the 1 MiB boundary, pipelined in one write and in uneven writes, are stored and read back intact", async ct =>
                    {
                        await using RestTestServer server = await MemoryRespServer.StartAsync(256L * 1024 * 1024, "noeviction", ct);
                        int[] sizes = new int[] { 16383, 16384, 16385, 65536, 1048575, 1048576, 1048577, 3 * 1048576 };
                        List<byte[][]> sets = new List<byte[][]>();
                        for (int i = 0; i < sizes.Length; i++)
                        {
                            sets.Add(new byte[][] { Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("pv" + i), Pattern(sizes[i], i + 11) });
                        }
                        sets.Add(new byte[][] { Encoding.ASCII.GetBytes("PING") });

                        using (RawResp client = await MemoryRespServer.ConnectAsync(server, ct))
                        {
                            await client.SendPipelineAsync(sets);
                            for (int i = 0; i < sizes.Length; i++) Check.Equal("+OK\r\n", await client.ReadAsync(), "SET " + sizes[i]);
                            Check.Equal("+PONG\r\n", await client.ReadAsync(), "PING after the values");
                            for (int i = 0; i < sizes.Length; i++)
                            {
                                string reply = await client.CommandAsync("GET", "pv" + i);
                                Check.Equal("$" + sizes[i] + "\r\n" + Encoding.Latin1.GetString(Pattern(sizes[i], i + 11)) + "\r\n", reply, "GET " + sizes[i]);
                            }
                        }

                        // The same pipeline in uneven writes, so lines and CRLFs straddle reads.
                        MemoryStream ms = new MemoryStream();
                        for (int i = 0; i < sizes.Length; i++)
                        {
                            byte[] f = Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("uv" + i), Pattern(sizes[i], i + 31));
                            ms.Write(f, 0, f.Length);
                        }
                        byte[] frame = ms.ToArray();
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                            tcp.NoDelay = true;
                            NetworkStream stream = tcp.GetStream();
                            Random random = new Random(17);
                            int offset = 0;
                            while (offset < frame.Length)
                            {
                                int n = Math.Min(frame.Length - offset, random.Next(3) == 0 ? random.Next(1, 4) : random.Next(1, 200000));
                                await stream.WriteAsync(frame.AsMemory(offset, n), ct);
                                offset += n;
                            }
                            StringBuilder expected = new StringBuilder();
                            for (int i = 0; i < sizes.Length; i++) expected.Append("+OK\r\n");
                            Check.Equal(expected.ToString(), await ReadUntilAsync(stream, expected.ToString(), ct), "replies to uneven writes");
                        }
                        using (RawResp client = await MemoryRespServer.ConnectAsync(server, ct))
                        {
                            for (int i = 0; i < sizes.Length; i++)
                            {
                                Check.Equal(":" + sizes[i] + "\r\n", await client.CommandAsync("STRLEN", "uv" + i), "STRLEN " + sizes[i]);
                                string reply = await client.CommandAsync("GET", "uv" + i);
                                Check.True(reply == "$" + sizes[i] + "\r\n" + Encoding.Latin1.GetString(Pattern(sizes[i], i + 31)) + "\r\n", "GET " + sizes[i] + " after uneven writes");
                            }
                        }
                    }),

                    new TestCaseDescriptor(Suite, "LargeValueBadTerminator", "A 1 MiB value followed by a bad terminator gets a protocol error after the earlier replies", async ct =>
                    {
                        await using RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct);
                        byte[] bad = Frame(Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes("k"), Pattern(1048576, 2));
                        bad[bad.Length - 1] = (byte)'x';
                        byte[] wire = Concat(Frame(Encoding.ASCII.GetBytes("PING")), bad);
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                            NetworkStream stream = tcp.GetStream();
                            await stream.WriteAsync(wire, ct);
                            string replies = await ReadToEndAsync(stream, ct);
                            Check.Equal("+PONG\r\n-ERR Protocol error: invalid bulk length\r\n", replies, "replies, then close");
                        }
                        using RawResp client = await MemoryRespServer.ConnectAsync(server, ct);
                        Check.Equal("$-1\r\n", await client.CommandAsync("GET", "k"), "nothing stored");
                    }),

                    new TestCaseDescriptor(Suite, "ProtocolErrorCloses", "A malformed request gets a protocol error and the connection closes; others are unaffected", async ct =>
                    {
                        await using RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct);
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                            NetworkStream stream = tcp.GetStream();
                            await stream.WriteAsync(Encoding.ASCII.GetBytes("*1\r\n$4\r\nPING\r\n*1\r\n$x\r\n"), ct);
                            string replies = await ReadToEndAsync(stream, ct);
                            Check.Equal("+PONG\r\n-ERR Protocol error: invalid bulk length\r\n", replies, "replies, then close");
                        }
                        using RawResp client = await MemoryRespServer.ConnectAsync(server, ct);
                        Check.Equal("+PONG\r\n", await client.CommandAsync("PING"), "server still serves");
                    }),

                    new TestCaseDescriptor(Suite, "CrossProtocolCloses", "POST and Host: lines close the connection with no reply, as Redis does, after the earlier replies", async ct =>
                    {
                        await using RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct);
                        foreach (string attack in new string[] { "POST / HTTP/1.1\r\n", "Host: 127.0.0.1\r\n" })
                        {
                            using (TcpClient tcp = new TcpClient())
                            {
                                await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                                NetworkStream stream = tcp.GetStream();
                                await stream.WriteAsync(Encoding.ASCII.GetBytes("*1\r\n$4\r\nPING\r\n" + attack + "*1\r\n$4\r\nPING\r\n"), ct);
                                string replies = await ReadToEndAsync(stream, ct);
                                Check.Equal("+PONG\r\n", replies, attack.Trim() + ": the earlier reply, then a close with nothing more");
                            }
                        }
                        using RawResp client = await MemoryRespServer.ConnectAsync(server, ct);
                        Check.Equal("+PONG\r\n", await client.CommandAsync("PING"), "server still serves");
                    })
                });
        }

        private static void Inline(string line, params string[] expected)
        {
            RespParseStatusEnum status = RespRequestParser.TryParse(Encoding.ASCII.GetBytes(line), out List<byte[]> args, out int consumed, out long _, out string? error);
            Check.Equal(RespParseStatusEnum.Complete, status, "inline " + line.Trim() + " (" + error + ")");
            Check.Equal(Encoding.ASCII.GetByteCount(line), consumed, "consumed " + line.Trim());
            Check.Equal(expected.Length, args.Count, "argument count of " + line.Trim());
            for (int i = 0; i < expected.Length; i++) Check.Equal(expected[i], Encoding.Latin1.GetString(args[i]), "argument " + i + " of " + line.Trim());
        }

        private static void ParseError(string wire, string expected)
        {
            RespParseStatusEnum status = RespRequestParser.TryParse(Encoding.ASCII.GetBytes(wire), out List<byte[]> _, out int _, out long _, out string? error);
            Check.Equal(RespParseStatusEnum.Error, status, "status of " + wire.Replace("\r\n", "\\r\\n", StringComparison.Ordinal));
            Check.Equal(expected, error, "error of " + wire.Replace("\r\n", "\\r\\n", StringComparison.Ordinal));
        }

        private static void ReaderError(string wire, string expected)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(wire);
            string shown = wire.Replace("\r\n", "\\r\\n", StringComparison.Ordinal);
            foreach (int chunk in new int[] { bytes.Length, 1 })
            {
                List<List<byte[]>> got = ReadAll(bytes, chunk, true, out long _, out string? error);
                Check.Equal(0, got.Count, "no request from " + shown);
                Check.Equal(expected, error, "error of " + shown + " in chunks of " + chunk);
            }
        }

        /// <summary>
        /// A RedisRespServer request reader with the framing PepperX's listener uses: CRLF checked after every bulk
        /// string and at most 1,048,576 arguments (Redis skips the two bytes and allows up to INT_MAX).
        /// </summary>
        private static RedisResp.RespRequestReader NewReader()
        {
            RedisResp.RespListenerSettings settings = new RedisResp.RespListenerSettings
            {
                Framing = RedisResp.RespFramingEnum.Redis,
                ValidateBulkTerminator = true,
                MaxMultibulkLength = RespRequestParser.MaxArguments,
                MaxBulkLength = RespRequestParser.MaxBulkBytes
            };
            return new RedisResp.RespRequestReader(settings);
        }

        /// <summary>
        /// Feed a wire to RedisRespServer's <see cref="RedisResp.RespRequestReader"/> as a listener does: in reads of
        /// at most <paramref name="chunk"/> bytes, each read going straight into a pending bulk string when
        /// <paramref name="direct"/> is set and nothing is buffered, otherwise through a buffer.
        /// </summary>
        private static List<List<byte[]>> ReadAll(byte[] wire, int chunk, bool direct, out long total, out string? error)
        {
            List<List<byte[]>> requests = new List<List<byte[]>>();
            RedisResp.RespRequestReader reader = NewReader();
            byte[] buffer = new byte[wire.Length + 1];
            int start = 0;
            int end = 0;
            int source = 0;
            total = 0;
            error = null;
            while (true)
            {
                while (start < end)
                {
                    RedisResp.RespParseStatusEnum status = reader.TryRead(new ReadOnlySpan<byte>(buffer, start, end - start), out List<byte[]> args, out int consumed, out RedisResp.RespProtocolErrorEnum _);
                    if (status == RedisResp.RespParseStatusEnum.Error)
                    {
                        error = reader.ErrorMessage;
                        return requests;
                    }
                    start += consumed;
                    if (status == RedisResp.RespParseStatusEnum.Incomplete) break;
                    total += reader.RequestBytes;
                    if (args!.Count > 0) requests.Add(args);
                }
                if (source >= wire.Length) return requests;
                if (direct && start == end && reader.HasPendingBulk)
                {
                    Memory<byte> target = reader.PendingBulk;
                    int n = Math.Min(Math.Min(chunk, target.Length), wire.Length - source);
                    wire.AsSpan(source, n).CopyTo(target.Span);
                    reader.AdvanceBulk(n);
                    source += n;
                    continue;
                }
                int take = Math.Min(chunk, wire.Length - source);
                Buffer.BlockCopy(wire, source, buffer, end, take);
                end += take;
                source += take;
            }
        }

        private static List<List<byte[]>> ParseAll(byte[] wire)
        {
            List<List<byte[]>> requests = new List<List<byte[]>>();
            int pos = 0;
            while (pos < wire.Length)
            {
                RespParseStatusEnum status = RespRequestParser.TryParse(new ReadOnlySpan<byte>(wire, pos, wire.Length - pos), out List<byte[]> args, out int consumed, out long _, out string? error);
                Check.Equal(RespParseStatusEnum.Complete, status, "parser status (" + error + ")");
                if (args.Count > 0) requests.Add(args);
                pos += consumed;
            }
            return requests;
        }

        private static void SameRequests(List<List<byte[]>> expected, List<List<byte[]>> actual, string label)
        {
            Check.Equal(expected.Count, actual.Count, label + ": request count");
            for (int i = 0; i < expected.Count && i < actual.Count; i++)
            {
                Check.Equal(expected[i].Count, actual[i].Count, label + ": argument count of request " + i);
                for (int j = 0; j < expected[i].Count && j < actual[i].Count; j++)
                {
                    Check.True(((ReadOnlySpan<byte>)expected[i][j]).SequenceEqual(actual[i][j]), label + ": argument " + j + " of request " + i);
                }
            }
        }

        private static byte[] Pattern(int length, int seed)
        {
            byte[] value = new byte[length];
            new Random(seed).NextBytes(value);
            return value;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            MemoryStream ms = new MemoryStream();
            foreach (byte[] p in parts) ms.Write(p, 0, p.Length);
            return ms.ToArray();
        }

        private static byte[] Frame(params byte[][] args)
        {
            MemoryStream ms = new MemoryStream();
            byte[] head = Encoding.ASCII.GetBytes("*" + args.Length + "\r\n");
            ms.Write(head, 0, head.Length);
            foreach (byte[] a in args)
            {
                byte[] len = Encoding.ASCII.GetBytes("$" + a.Length + "\r\n");
                ms.Write(len, 0, len.Length);
                ms.Write(a, 0, a.Length);
                ms.WriteByte((byte)'\r');
                ms.WriteByte((byte)'\n');
            }
            return ms.ToArray();
        }

        private static async Task<string> ReadUntilAsync(NetworkStream stream, string terminator, CancellationToken ct)
        {
            StringBuilder sb = new StringBuilder();
            byte[] buffer = new byte[65536];
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                while (!sb.ToString().EndsWith(terminator, StringComparison.Ordinal))
                {
                    int n = await stream.ReadAsync(buffer, timeout.Token);
                    if (n == 0) break;
                    sb.Append(Encoding.Latin1.GetString(buffer, 0, n));
                }
            }
            return sb.ToString();
        }

        private static async Task<string> ReadToEndAsync(NetworkStream stream, CancellationToken ct)
        {
            StringBuilder sb = new StringBuilder();
            byte[] buffer = new byte[4096];
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                while (true)
                {
                    int n;
                    try
                    {
                        n = await stream.ReadAsync(buffer, timeout.Token);
                    }
                    catch (IOException)
                    {
                        break;
                    }
                    if (n == 0) break;
                    sb.Append(Encoding.Latin1.GetString(buffer, 0, n));
                }
            }
            return sb.ToString();
        }
    }
}
