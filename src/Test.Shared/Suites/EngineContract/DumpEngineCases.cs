namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Responses;

    /// <summary>
    /// T-ENG-RDB: the <see cref="IDumpEngine"/> operations. The text steps (missing keys and the errors RESTORE
    /// checks in Redis's order) are validated against Redis; the binary payloads run in a typed body, since script
    /// arguments are text. T-RDB-70 to T-RDB-74 cover every type against Redis.
    /// </summary>
    internal static class DumpEngineCases
    {
        private const string Binary = "Payloads are binary and run in a typed body; T-RDB-70 to T-RDB-74 compare DUMP and RESTORE with Redis";

        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-RDB-01", "DumpAsync", "DUMP gives Redis's payload for a value (here 'hello', byte for byte) and null for a missing key", Binary);
            c.TypedBody = DumpBodyAsync;
            c.Reply("_\r\n", "DUMP", "teng:RDB-01:missing");
            c.Reply("+OK\r\n", "SET", "teng:RDB-01:k", "v", "PX", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-RDB-02", "RestoreAsync", "RESTORE checks the TTL, then BUSYKEY, then the payload, as Redis does, and restores values with REPLACE and ABSTTL", Binary);
            c.TypedBody = RestoreBodyAsync;
            c.Reply("-ERR Invalid TTL value, must be >= 0\r\n", "RESTORE", "teng:RDB-02:k", "-1", "x");
            c.Reply("-ERR DUMP payload version or checksum are wrong\r\n", "RESTORE", "teng:RDB-02:k", "0", "not a payload");
            c.Reply("+OK\r\n", "SET", "teng:RDB-02:k", "v");
            c.Reply("-BUSYKEY Target key name already exists.\r\n", "RESTORE", "teng:RDB-02:k", "0", "not a payload");
            c.Reply("-ERR DUMP payload version or checksum are wrong\r\n", "RESTORE", "teng:RDB-02:k", "0", "not a payload", "REPLACE");
            c.Reply("-ERR syntax error\r\n", "RESTORE", "teng:RDB-02:k", "0", "x", "REPLACE", "BOGUS");
            c.Reply("$1\r\nv\r\n", "GET", "teng:RDB-02:k");
            cases.Add(c);
        }

        private static async Task DumpBodyAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token)
        {
            Expect("+OK\r\n", await RunAsync(engine, context, token, B("SET"), B("teng:RDB-01:t"), B("hello")).ConfigureAwait(false), "SET");
            string reply = await RunAsync(engine, context, token, B("DUMP"), B("teng:RDB-01:t")).ConfigureAwait(false);
            string payload = Encoding.Latin1.GetString(Convert.FromHexString("000568656c6c6f1100f4c8c8e2893f62b6"));
            Expect("$17\r\n" + payload + "\r\n", reply, "DUMP of 'hello'");
            await RunAsync(engine, context, token, B("DEL"), B("teng:RDB-01:t")).ConfigureAwait(false);
        }

        private static async Task RestoreBodyAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token)
        {
            byte[] hello = RdbValueCodec.Default.EncodeString(B("hello"));
            byte[] list = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(DurableTestHelper.List("a", "b"), null));
            Expect("+OK\r\n", await RunAsync(engine, context, token, B("RESTORE"), B("teng:RDB-02:t"), B("0"), hello).ConfigureAwait(false), "RESTORE");
            Expect("$5\r\nhello\r\n", await RunAsync(engine, context, token, B("GET"), B("teng:RDB-02:t")).ConfigureAwait(false), "GET");
            Expect("-BUSYKEY Target key name already exists.\r\n", await RunAsync(engine, context, token, B("RESTORE"), B("teng:RDB-02:t"), B("0"), hello).ConfigureAwait(false), "BUSYKEY");
            Expect("+OK\r\n", await RunAsync(engine, context, token, B("RESTORE"), B("teng:RDB-02:t"), B("4102444800000"), list, B("REPLACE"), B("ABSTTL")).ConfigureAwait(false), "RESTORE REPLACE ABSTTL");
            Expect("*2\r\n$1\r\na\r\n$1\r\nb\r\n", await RunAsync(engine, context, token, B("LRANGE"), B("teng:RDB-02:t"), B("0"), B("-1")).ConfigureAwait(false), "LRANGE");
            Expect(":4102444800000\r\n", await RunAsync(engine, context, token, B("PEXPIRETIME"), B("teng:RDB-02:t")).ConfigureAwait(false), "PEXPIRETIME");
            Expect("+OK\r\n", await RunAsync(engine, context, token, B("RESTORE"), B("teng:RDB-02:t"), B("1"), hello, B("REPLACE"), B("ABSTTL")).ConfigureAwait(false), "RESTORE with a past time");
            Expect(":0\r\n", await RunAsync(engine, context, token, B("EXISTS"), B("teng:RDB-02:t")).ConfigureAwait(false), "deleted by a past time");
        }

        private static async Task<string> RunAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params byte[][] args)
        {
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>(args.Length);
            foreach (byte[] a in args) list.Add(a);
            try
            {
                CommandReply reply = await DataTypeCommandParser.Parse(list).ExecuteAsync(engine, context, token).ConfigureAwait(false);
                return CommandReplyWire.Render(reply, ReplyProtocolEnum.Resp3);
            }
            catch (CommandException e)
            {
                return "-" + e.Message + "\r\n";
            }
        }

        private static void Expect(string expected, string actual, string what)
        {
            Test.Shared.Check.Equal(expected.Replace("\r\n", "\\r\\n"), actual.Replace("\r\n", "\\r\\n"), what);
        }

        private static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }
    }
}
