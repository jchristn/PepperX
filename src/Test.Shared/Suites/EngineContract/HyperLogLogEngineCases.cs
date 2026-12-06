namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.HyperLogLogs.IHyperLogLogEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class HyperLogLogEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-024", "HyperLogLogAddAsync", "PFADD reports a change, creates an empty HLL with no elements, keeps Redis's exact representation, and rejects non-HLL strings");
            c.Reply(":1\r\n", "PFADD", "teng:024:h", "a", "b", "c");
            c.Reply(":0\r\n", "PFADD", "teng:024:h", "a");
            c.Reply(":0\r\n", "PFADD", "teng:024:h");
            c.Reply("$27\r\nHYLL\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0080`\u00F3\u0080P\u00B1\u0084K\u00FB\u0080BZ\r\n", "GET", "teng:024:h");
            c.Reply(":1\r\n", "PFADD", "teng:024:n");
            c.Reply(":1\r\n", "EXISTS", "teng:024:n");
            c.Reply(":0\r\n", "PFADD", "teng:024:n");
            c.Reply("$18\r\nHYLL\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0080\u007F\u00FF\r\n", "GET", "teng:024:n");
            c.Reply("+OK\r\n", "SET", "teng:024:s", "notanhll");
            c.Reply("-WRONGTYPE Key is not a valid HyperLogLog string value.\r\n", "PFADD", "teng:024:s", "x");
            c.Reply(":1\r\n", "RPUSH", "teng:024:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "PFADD", "teng:024:l", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-025", "HyperLogLogCountAsync", "PFCOUNT estimates one HLL, writes the cached cardinality back, and estimates unions");
            c.Reply(":1\r\n", "PFADD", "teng:025:a", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10");
            c.Reply(":1\r\n", "PFADD", "teng:025:b", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15");
            c.Reply(":10\r\n", "PFCOUNT", "teng:025:a");
            c.Reply("$47\r\nHYLL\u0001\u0000\u0000\u0000\n\u0000\u0000\u0000\u0000\u0000\u0000\u0000A\u00EE\u0084H#\u0080SQ\u0080L\u00E0\u0080@\u0092\u0080L?\u0080B\u00D7\u0080B\u0012\u008C@\u00B8\u0080\u0015\u0084C\"\r\n", "GET", "teng:025:a");
            c.Reply(":11\r\n", "PFCOUNT", "teng:025:b");
            c.Reply(":15\r\n", "PFCOUNT", "teng:025:a", "teng:025:b");
            c.Reply(":15\r\n", "PFCOUNT", "teng:025:a", "teng:025:b", "teng:025:a");
            c.Reply(":0\r\n", "PFCOUNT", "teng:025:missing");
            c.Reply(":10\r\n", "PFCOUNT", "teng:025:a", "teng:025:missing");
            c.Reply("+OK\r\n", "SET", "teng:025:s", "x");
            c.Reply("-WRONGTYPE Key is not a valid HyperLogLog string value.\r\n", "PFCOUNT", "teng:025:s");
            c.Reply(":1\r\n", "RPUSH", "teng:025:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "PFCOUNT", "teng:025:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-026", "HyperLogLogMergeAsync", "PFMERGE unions sources into the destination, creating it even with no sources");
            c.Reply(":1\r\n", "PFADD", "teng:026:a", "1", "2", "3");
            c.Reply(":1\r\n", "PFADD", "teng:026:b", "3", "4", "5");
            c.Reply("+OK\r\n", "PFMERGE", "teng:026:d", "teng:026:a", "teng:026:b");
            c.Reply(":5\r\n", "PFCOUNT", "teng:026:d");
            c.Reply("$33\r\nHYLL\u0001\u0000\u0000\u0000\u0005\u0000\u0000\u0000\u0000\u0000\u0000\u0000A\u00EE\u0084H#\u0080SQ\u0080Mt\u0080Q,\u008CC\u00F3\r\n", "GET", "teng:026:d");
            c.Reply("+OK\r\n", "PFMERGE", "teng:026:e");
            c.Reply(":1\r\n", "EXISTS", "teng:026:e");
            c.Reply("$18\r\nHYLL\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0080\u007F\u00FF\r\n", "GET", "teng:026:e");
            c.Reply("+OK\r\n", "PFMERGE", "teng:026:d", "teng:026:missing");
            c.Reply(":5\r\n", "PFCOUNT", "teng:026:d");
            c.Reply(":1\r\n", "PFADD", "teng:026:d", "6");
            c.Reply("+OK\r\n", "PFMERGE", "teng:026:d", "teng:026:a");
            c.Reply(":6\r\n", "PFCOUNT", "teng:026:d");
            c.Reply("+OK\r\n", "SET", "teng:026:s", "x");
            c.Reply("-WRONGTYPE Key is not a valid HyperLogLog string value.\r\n", "PFMERGE", "teng:026:d", "teng:026:s");
            c.Reply("-WRONGTYPE Key is not a valid HyperLogLog string value.\r\n", "PFMERGE", "teng:026:s", "teng:026:a");
            cases.Add(c);
        }
    }
}
