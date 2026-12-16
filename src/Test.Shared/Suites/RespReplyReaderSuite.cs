namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using PepperX.Server.Api.Resp;
    using Touchstone.Core;

    /// <summary>
    /// The shared RESP reply reader in PepperX.Core (archive/WARDEN_PLAN.md P4): every RESP2 and RESP3 reply type, attributes,
    /// pipelined replies, partial input fed a byte at a time, malformed replies, a round trip through the reply
    /// writer, and pushes read from a live server. Also covers pipelined requests through the shared request parser.
    /// </summary>
    public static class RespReplyReaderSuite
    {
        private const string Suite = "RespReplyReader";

        private static readonly string _Composite =
            "*3\r\n" +
            ">3\r\n$7\r\nmessage\r\n$2\r\nch\r\n$5\r\nhello\r\n" +
            "%2\r\n+a\r\n~2\r\n:1\r\n#t\r\n$1\r\nb\r\n,2.5\r\n" +
            "*4\r\n_\r\n(12345678901234567890\r\n=8\r\ntxt:abcd\r\n!5\r\nERR x\r\n";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                Suite,
                "RESP reply reader and pipelined requests (PepperX.Core)",
                new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(Suite, "Resp2Types", "Simple string, error, integer, bulk, empty bulk, null bulk, null array, and nested arrays", ct =>
                    {
                        CommandReply simple = Read("+OK\r\n");
                        Check.Equal(CommandReplyKindEnum.SimpleString, simple.Kind, "simple kind");
                        Check.Equal("OK", simple.AsString(), "simple text");

                        CommandReply error = Read("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n");
                        Check.True(error.IsError, "error kind");
                        Check.Equal("WRONGTYPE Operation against a key holding the wrong kind of value", error.AsString(), "error text");

                        Check.Equal(-42L, Read(":-42\r\n").Integer, "negative integer");
                        Check.Equal(Int64.MaxValue, Read(":9223372036854775807\r\n").Integer, "largest integer");

                        CommandReply bulk = Read("$7\r\nhe\r\nllo\r\n");
                        Check.Equal(CommandReplyKindEnum.BulkString, bulk.Kind, "bulk kind");
                        Check.Equal("he\r\nllo", bulk.AsString(), "bulk carries CR and LF");
                        Check.Equal(0, Read("$0\r\n\r\n").Bytes!.Length, "empty bulk");

                        CommandReply nilBulk = Read("$-1\r\n");
                        Check.True(nilBulk.IsNull && !nilBulk.NullIsArray, "null bulk");
                        CommandReply nilArray = Read("*-1\r\n");
                        Check.True(nilArray.IsNull && nilArray.NullIsArray, "null array");

                        CommandReply array = Read("*3\r\n:1\r\n*2\r\n$1\r\na\r\n$-1\r\n*0\r\n");
                        Check.Equal(CommandReplyKindEnum.Array, array.Kind, "array kind");
                        Check.Equal(3, array.Items!.Count, "array length");
                        Check.Equal(1L, array.Items[0].Integer, "first item");
                        Check.Equal("a", array.Items[1].Items![0].AsString(), "nested item");
                        Check.True(array.Items[1].Items![1].IsNull, "nested null");
                        Check.Equal(0, array.Items[2].Items!.Count, "empty array");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "Resp3Types", "Map, set, push, double, boolean, null, big number, verbatim string, and bulk error", ct =>
                    {
                        CommandReply map = Read("%2\r\n+first\r\n:1\r\n$6\r\nsecond\r\n%1\r\n+x\r\n_\r\n");
                        Check.Equal(CommandReplyKindEnum.Map, map.Kind, "map kind");
                        Check.Equal(2, map.Entries!.Count, "map size");
                        Check.Equal("first", map.Entries[0].Key.AsString(), "first key");
                        Check.Equal(1L, map.Entries[0].Value.Integer, "first value");
                        Check.Equal(CommandReplyKindEnum.Map, map.Entries[1].Value.Kind, "nested map");

                        CommandReply set = Read("~3\r\n$1\r\na\r\n$1\r\nb\r\n:3\r\n");
                        Check.Equal(CommandReplyKindEnum.Set, set.Kind, "set kind");
                        Check.Equal(3, set.Items!.Count, "set size");

                        CommandReply push = Read(">3\r\n$7\r\nmessage\r\n$7\r\nchannel\r\n$5\r\nhello\r\n");
                        Check.Equal(CommandReplyKindEnum.Push, push.Kind, "push kind");
                        Check.Equal("message", push.Items![0].AsString(), "push type");
                        Check.Equal("hello", push.Items[2].AsString(), "push payload");

                        Check.Equal(3.25, Read(",3.25\r\n").Double, "double");
                        Check.Equal(-1.5e-10, Read(",-1.5e-10\r\n").Double, "double with exponent");
                        Check.Equal(10.0, Read(",10\r\n").Double, "integral double");
                        Check.True(Double.IsPositiveInfinity(Read(",inf\r\n").Double), "inf");
                        Check.True(Double.IsNegativeInfinity(Read(",-inf\r\n").Double), "-inf");
                        Check.True(Double.IsNaN(Read(",nan\r\n").Double), "nan");
                        Check.Equal(CommandReplyKindEnum.Double, Read(",1\r\n").Kind, "double kind");

                        Check.True(Read("#t\r\n").Boolean, "true");
                        Check.False(Read("#f\r\n").Boolean, "false");
                        Check.Equal(CommandReplyKindEnum.Boolean, Read("#t\r\n").Kind, "boolean kind");

                        CommandReply nil = Read("_\r\n");
                        Check.True(nil.IsNull, "null");

                        CommandReply big = Read("(-3492890328409238509324850943850943825024385\r\n");
                        Check.Equal(CommandReplyKindEnum.BigNumber, big.Kind, "big number kind");
                        Check.Equal("-3492890328409238509324850943850943825024385", big.AsString(), "big number digits");

                        CommandReply verbatim = Read("=15\r\ntxt:Some string\r\n");
                        Check.Equal(CommandReplyKindEnum.Verbatim, verbatim.Kind, "verbatim kind");
                        Check.Equal("txt", verbatim.VerbatimFormat, "verbatim format");
                        Check.Equal("Some string", verbatim.AsString(), "verbatim text");

                        CommandReply bulkError = Read("!21\r\nSYNTAX invalid syntax\r\n");
                        Check.True(bulkError.IsError, "bulk error is an error");
                        Check.Equal("SYNTAX invalid syntax", bulkError.AsString(), "bulk error text");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "Attributes", "An attribute is read and dropped; the reply it annotates is returned and both are consumed", ct =>
                    {
                        string wire = "|1\r\n+key-popularity\r\n%2\r\n$1\r\na\r\n,0.1923\r\n$1\r\nb\r\n,0.0012\r\n*2\r\n:2\r\n:3\r\n";
                        CommandReply reply = Read(wire);
                        Check.Equal(CommandReplyKindEnum.Array, reply.Kind, "annotated reply");
                        Check.Equal(2, reply.Items!.Count, "items");
                        Check.Equal(3L, reply.Items[1].Integer, "second item");

                        CommandReply nested = Read("*2\r\n|1\r\n+ttl\r\n:3600\r\n$1\r\nv\r\n:7\r\n");
                        Check.Equal("v", nested.Items![0].AsString(), "attribute inside an array");
                        Check.Equal(7L, nested.Items[1].Integer, "item after the annotated one");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "EveryPrefixIncomplete", "Every strict prefix of a reply is incomplete with nothing returned, and a bulk length gives a lower bound on what is needed", ct =>
                    {
                        byte[] wire = Encoding.ASCII.GetBytes(_Composite);
                        for (int n = 0; n < wire.Length; n++)
                        {
                            ReadOnlySpan<byte> prefix = new ReadOnlySpan<byte>(wire, 0, n);
                            RespParseStatusEnum measured = RespReplyReader.TryMeasure(prefix, out int length, out long needed, out string? error);
                            Check.Equal(RespParseStatusEnum.Incomplete, measured, "measure of a " + n + "-byte prefix (" + error + ")");
                            Check.Equal(0, length, "length of a " + n + "-byte prefix");
                            if (needed > 0) Check.True(needed > n && needed <= wire.Length, "needed after " + n + " bytes is " + needed);

                            RespParseStatusEnum read = RespReplyReader.TryRead(prefix, out CommandReply? reply, out int consumed, out long _, out string? _);
                            Check.Equal(RespParseStatusEnum.Incomplete, read, "read of a " + n + "-byte prefix");
                            Check.True(reply == null && consumed == 0, "nothing returned for a " + n + "-byte prefix");
                        }

                        Check.Equal(RespParseStatusEnum.Complete, RespReplyReader.TryMeasure(wire, out int whole, out long _, out string? _), "measure of the whole reply");
                        Check.Equal(wire.Length, whole, "measured length");
                        CommandReply all = Read(_Composite);
                        Check.Equal(CommandReplyKindEnum.Push, all.Items![0].Kind, "push inside");
                        Check.Equal(CommandReplyKindEnum.Map, all.Items[1].Kind, "map inside");
                        Check.Equal(CommandReplyKindEnum.Set, all.Items[1].Entries![0].Value.Kind, "set inside the map");
                        Check.Equal(2.5, all.Items[1].Entries![1].Value.Double, "double inside the map");
                        Check.True(all.Items[2].Items![0].IsNull, "null inside");
                        Check.Equal(CommandReplyKindEnum.BigNumber, all.Items[2].Items![1].Kind, "big number inside");
                        Check.Equal("abcd", all.Items[2].Items![2].AsString(), "verbatim inside");
                        Check.True(all.Items[2].Items![3].IsError, "bulk error inside");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "PipelinedReplies", "A stream of replies splits into replies whether it arrives whole or a byte at a time", ct =>
                    {
                        string[] replies = new string[]
                        {
                            "+OK\r\n", ":1\r\n", "$-1\r\n", "*-1\r\n", _Composite, "$3\r\nabc\r\n", "-ERR no\r\n",
                            ">2\r\n$9\r\nsubscribe\r\n:1\r\n", "%0\r\n", "~0\r\n", "*0\r\n", "#f\r\n", "_\r\n"
                        };
                        byte[] stream = Encoding.ASCII.GetBytes(String.Concat(replies));

                        int offset = 0;
                        for (int i = 0; i < replies.Length; i++)
                        {
                            RespParseStatusEnum status = RespReplyReader.TryMeasure(new ReadOnlySpan<byte>(stream, offset, stream.Length - offset), out int length, out long _, out string? error);
                            Check.Equal(RespParseStatusEnum.Complete, status, "reply " + i + " (" + error + ")");
                            Check.Equal(Encoding.ASCII.GetByteCount(replies[i]), length, "length of reply " + i);
                            offset += length;
                        }
                        Check.Equal(stream.Length, offset, "every byte consumed");

                        List<CommandReply> trickled = new List<CommandReply>();
                        List<byte> pending = new List<byte>();
                        foreach (byte b in stream)
                        {
                            pending.Add(b);
                            while (true)
                            {
                                byte[] buffer = pending.ToArray();
                                RespParseStatusEnum status = RespReplyReader.TryRead(buffer, out CommandReply? reply, out int consumed, out long _, out string? error);
                                Check.True(status != RespParseStatusEnum.Error, "no error while trickling (" + error + ")");
                                if (status != RespParseStatusEnum.Complete) break;
                                trickled.Add(reply!);
                                pending.RemoveRange(0, consumed);
                            }
                        }
                        Check.Equal(replies.Length, trickled.Count, "replies read a byte at a time");
                        Check.Equal(0, pending.Count, "nothing left over");
                        Check.Equal(CommandReplyKindEnum.Push, trickled[7].Kind, "push read a byte at a time");
                        Check.Equal("abc", trickled[5].AsString(), "bulk read a byte at a time");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "Malformed", "Malformed replies are errors, and Parse rejects truncated input and trailing bytes", ct =>
                    {
                        Malformed("?x\r\n");
                        Malformed("#x\r\n");
                        Malformed("#tt\r\n");
                        Malformed(":12a\r\n");
                        Malformed(",abc\r\n");
                        Malformed("(12x\r\n");
                        Malformed("_x\r\n");
                        Malformed("$3\r\nabcde\r\n");
                        Malformed("$-2\r\n");
                        Malformed("~-1\r\n");
                        Malformed("%-1\r\n");
                        Malformed("=3\r\nabc\r\n");
                        Malformed("+OK\n");
                        Malformed("+O\rK\r\n");
                        Malformed("*1\r\n:x\r\n");
                        StringBuilder deep = new StringBuilder();
                        for (int i = 0; i <= RespReplyReader.MaxDepth + 1; i++) deep.Append("*1\r\n");
                        deep.Append(":1\r\n");
                        Malformed(deep.ToString());
                        Malformed(":" + new string('1', RespReplyReader.MaxLineBytes + 10));

                        CommandReply sixHundred = Read("*" + 600 + "\r\n" + String.Concat(Enumerable.Repeat(":1\r\n", 600)));
                        Check.Equal(600, sixHundred.Items!.Count, "wide arrays are fine; only depth is limited");

                        Check.Throws<FormatException>(() => RespReplyReader.Parse(Encoding.ASCII.GetBytes("$5\r\nab")), "truncated");
                        Check.Throws<FormatException>(() => RespReplyReader.Parse(Encoding.ASCII.GetBytes("+OK\r\n+OK\r\n")), "trailing bytes");
                        Check.Throws<FormatException>(() => RespReplyReader.Parse(Encoding.ASCII.GetBytes("?\r\n")), "unknown type");
                        Check.Throws<ArgumentNullException>(() => RespReplyReader.Parse(null!), "null input");

                        Check.Equal(RespParseStatusEnum.Incomplete, RespReplyReader.TryMeasure("*100000000\r\n"u8, out int _, out long _, out string? _), "a huge declared count waits for bytes rather than allocating");
                        Check.Equal(RespParseStatusEnum.Incomplete, RespReplyReader.TryRead("*100000000\r\n:1\r\n"u8, out CommandReply? _, out int _, out long _, out string? _), "a huge declared count waits for bytes rather than allocating");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "WriterRoundTrip", "Replies written by PepperX's reply writer in RESP2 and RESP3 read back and write out to the same bytes", ct =>
                    {
                        List<CommandReply> samples = new List<CommandReply>
                        {
                            CommandReply.Ok,
                            CommandReply.Error("ERR something went wrong"),
                            CommandReply.Int(-7),
                            CommandReply.Bulk(new byte[] { 0, 13, 10, 255 }),
                            CommandReply.Nil,
                            CommandReply.NilArray,
                            CommandReply.EmptyArray,
                            CommandReply.Dbl(1.5),
                            CommandReply.Dbl(Double.PositiveInfinity),
                            CommandReply.Bool(true),
                            CommandReply.BigNumber("123456789012345678901234567890"),
                            CommandReply.Verbatim("txt", "line one\r\nline two"),
                            CommandReply.SetOf(new CommandReply[] { CommandReply.Bulk("a"), CommandReply.Bulk("b") }),
                            CommandReply.PushOf(new CommandReply[] { CommandReply.Bulk("message"), CommandReply.Bulk("ch"), CommandReply.Bulk("payload") }),
                            CommandReply.MapOf(new List<KeyValuePair<CommandReply, CommandReply>>
                            {
                                new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("server"), CommandReply.Bulk("redis")),
                                new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("proto"), CommandReply.Int(3)),
                                new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("modules"), CommandReply.EmptyArray)
                            }),
                            CommandReply.Arr(CommandReply.Int(1), CommandReply.Arr(CommandReply.Bulk("x"), CommandReply.Nil), CommandReply.Dbl(0.25))
                        };
                        foreach (bool resp3 in new bool[] { false, true })
                        {
                            foreach (CommandReply sample in samples)
                            {
                                byte[] wire = RespReplyWriter.ToBytes(sample, resp3);
                                CommandReply read = RespReplyReader.Parse(wire);
                                byte[] again = RespReplyWriter.ToBytes(read, resp3);
                                Check.Equal(Encoding.Latin1.GetString(wire), Encoding.Latin1.GetString(again), (resp3 ? "RESP3 " : "RESP2 ") + sample.Kind + " round trip");
                            }
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "PipelinedRequests", "A pipeline of requests split at every byte boundary parses to the same commands", ct =>
                    {
                        byte[] stream = Encoding.ASCII.GetBytes("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$5\r\nvalue\r\n*2\r\n$3\r\nGET\r\n$1\r\nk\r\nPING\r\n*1\r\n$4\r\nQUIT\r\n");
                        string[] expected = new string[] { "SET k value", "GET k", "PING", "QUIT" };
                        for (int split = 1; split < stream.Length; split++)
                        {
                            List<string> commands = new List<string>();
                            List<byte> pending = new List<byte>();
                            foreach (int end in new int[] { split, stream.Length })
                            {
                                int from = end == split ? 0 : split;
                                for (int i = from; i < end; i++) pending.Add(stream[i]);
                                while (true)
                                {
                                    RespParseStatusEnum status = RespRequestParser.TryParse(pending.ToArray(), out List<byte[]> args, out int consumed, out long _, out string? error);
                                    Check.True(status != RespParseStatusEnum.Error, "no error at split " + split + " (" + error + ")");
                                    if (status != RespParseStatusEnum.Complete) break;
                                    List<string> words = new List<string>();
                                    foreach (byte[] a in args) words.Add(Encoding.ASCII.GetString(a));
                                    commands.Add(String.Join(" ", words));
                                    pending.RemoveRange(0, consumed);
                                }
                            }
                            Check.Equal(String.Join("|", expected), String.Join("|", commands), "commands at split " + split);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "LiveServerPushes", "RESP3 replies and pub/sub pushes from a live node are read incrementally in small chunks", async ct =>
                    {
                        RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct);
                        await using (server)
                        using (TcpClient subscriber = new TcpClient())
                        {
                            await subscriber.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                            subscriber.NoDelay = true;
                            NetworkStream stream = subscriber.GetStream();
                            await stream.WriteAsync(Encoding.ASCII.GetBytes("*2\r\n$5\r\nHELLO\r\n$1\r\n3\r\n*2\r\n$9\r\nSUBSCRIBE\r\n$4\r\nnews\r\n"), ct);
                            List<CommandReply> first = await ReadRepliesAsync(stream, 2, ct);
                            Check.Equal(CommandReplyKindEnum.Map, first[0].Kind, "HELLO 3 replies with a map");
                            Check.Equal(CommandReplyKindEnum.Push, first[1].Kind, "subscribe confirmation is a push");
                            Check.Equal("subscribe", first[1].Items![0].AsString(), "push kind");

                            using (RawResp publisher = await MemoryRespServer.ConnectAsync(server, ct))
                            {
                                Check.Equal(":1\r\n", await publisher.CommandAsync("PUBLISH", "news", "extra extra"), "one subscriber");
                            }
                            List<CommandReply> message = await ReadRepliesAsync(stream, 1, ct);
                            Check.Equal(CommandReplyKindEnum.Push, message[0].Kind, "message is a push");
                            Check.Equal("message", message[0].Items![0].AsString(), "message kind");
                            Check.Equal("news", message[0].Items![1].AsString(), "channel");
                            Check.Equal("extra extra", message[0].Items![2].AsString(), "payload");
                        }
                    })
                });
        }

        private static CommandReply Read(string wire)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(wire);
            RespParseStatusEnum status = RespReplyReader.TryRead(bytes, out CommandReply? reply, out int consumed, out long _, out string? error);
            string shown = wire.Replace("\r\n", "\\r\\n", StringComparison.Ordinal);
            Check.Equal(RespParseStatusEnum.Complete, status, "status of " + shown + " (" + error + ")");
            Check.Equal(bytes.Length, consumed, "consumed of " + shown);
            Check.NotNull(reply, "reply of " + shown);
            CommandReply parsed = RespReplyReader.Parse(bytes);
            Check.Equal(reply!.Kind, parsed.Kind, "Parse agrees with TryRead for " + shown);
            return reply;
        }

        private static void Malformed(string wire)
        {
            string shown = wire.Length > 64 ? wire.Substring(0, 64) + "..." : wire;
            shown = shown.Replace("\r\n", "\\r\\n", StringComparison.Ordinal);
            byte[] bytes = Encoding.ASCII.GetBytes(wire);
            RespParseStatusEnum status = RespReplyReader.TryRead(bytes, out CommandReply? reply, out int consumed, out long _, out string? error);
            Check.Equal(RespParseStatusEnum.Error, status, "status of " + shown);
            Check.True(reply == null && consumed == 0, "nothing returned for " + shown);
            Check.True(!String.IsNullOrEmpty(error), "error text for " + shown);
            Check.Equal(RespParseStatusEnum.Error, RespReplyReader.TryMeasure(bytes, out int _, out long _, out string? _), "measure of " + shown);
        }

        private static async Task<List<CommandReply>> ReadRepliesAsync(NetworkStream stream, int count, CancellationToken ct)
        {
            List<CommandReply> replies = new List<CommandReply>();
            MemoryStream pending = new MemoryStream();
            byte[] chunk = new byte[7];
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                while (replies.Count < count)
                {
                    int n = await stream.ReadAsync(chunk, 0, chunk.Length, timeout.Token).ConfigureAwait(false);
                    if (n == 0) throw new IOException("Connection closed after " + replies.Count + " replies.");
                    pending.Write(chunk, 0, n);
                    while (replies.Count < count)
                    {
                        byte[] buffer = pending.ToArray();
                        RespParseStatusEnum status = RespReplyReader.TryRead(buffer, out CommandReply? reply, out int consumed, out long _, out string? error);
                        if (status == RespParseStatusEnum.Error) throw new InvalidDataException("Reply error: " + error);
                        if (status == RespParseStatusEnum.Incomplete) break;
                        replies.Add(reply!);
                        pending = new MemoryStream();
                        pending.Write(buffer, consumed, buffer.Length - consumed);
                    }
                }
            }
            return replies;
        }
    }
}
