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
    using PepperX.Core.Resp;
    using PepperX.Server.Api.Resp;
    using Touchstone.Core;

    /// <summary>
    /// The RESP listener and request parser (REDIS_PERFORMANCE_COMPARISON.md P1): multibulk and inline parsing,
    /// partial and split frames, protocol errors, deep pipelines, and large values arriving over many reads.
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
