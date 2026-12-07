namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Probabilistic.IBloomEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:PRB-&lt;nn&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b.
    /// </summary>
    internal static class BloomEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-PRB-01", "BloomReserveAsync", "BF.RESERVE creates a filter with its parameters, refuses an existing key, and reports TYPE MBbloom--");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-01:b", "0.01", "100");
            c.Reply("-ERR item exists\r\n", "BF.RESERVE", "teng:PRB-01:b", "0.01", "100");
            c.Reply("+MBbloom--\r\n", "TYPE", "teng:PRB-01:b");
            c.Reply("$3\r\nraw\r\n", "OBJECT", "ENCODING", "teng:PRB-01:b");
            c.Reply("%5\r\n+Capacity\r\n:100\r\n+Size\r\n:240\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:0\r\n+Expansion rate\r\n:2\r\n", "BF.INFO", "teng:PRB-01:b");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-01:n", "0.001", "50", "NONSCALING");
            c.Reply("%5\r\n+Capacity\r\n:50\r\n+Size\r\n:192\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:0\r\n+Expansion rate\r\n_\r\n", "BF.INFO", "teng:PRB-01:n");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-01:e", "0.1", "20", "EXPANSION", "4");
            c.Reply("%1\r\n+Expansion rate\r\n:4\r\n", "BF.INFO", "teng:PRB-01:e", "EXPANSION");
            c.Reply("+OK\r\n", "SET", "teng:PRB-01:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.RESERVE", "teng:PRB-01:s", "0.01", "100");
            c.Reply(":3\r\n", "EXISTS", "teng:PRB-01:b", "teng:PRB-01:n", "teng:PRB-01:e");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-02", "BloomAddAsync", "BF.ADD, BF.MADD, and BF.INSERT add items, create filters with the given options, and honor NOCREATE");
            c.Reply("#t\r\n", "BF.ADD", "teng:PRB-02:a", "x");
            c.Reply("#f\r\n", "BF.ADD", "teng:PRB-02:a", "x");
            c.Reply("*3\r\n#f\r\n#t\r\n#t\r\n", "BF.MADD", "teng:PRB-02:a", "x", "y", "z");
            c.Reply("*2\r\n#t\r\n#f\r\n", "BF.INSERT", "teng:PRB-02:a", "ITEMS", "q", "y");
            c.Reply(":4\r\n", "BF.CARD", "teng:PRB-02:a");
            c.Reply("%5\r\n+Capacity\r\n:100\r\n+Size\r\n:240\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:4\r\n+Expansion rate\r\n:2\r\n", "BF.INFO", "teng:PRB-02:a");
            c.Reply("-ERR not found\r\n", "BF.INSERT", "teng:PRB-02:m", "NOCREATE", "ITEMS", "q");
            c.Reply(":0\r\n", "EXISTS", "teng:PRB-02:m");
            c.Reply("*2\r\n#t\r\n#t\r\n", "BF.INSERT", "teng:PRB-02:c", "CAPACITY", "10", "ERROR", "0.001", "EXPANSION", "3", "ITEMS", "a", "b");
            c.Reply("%5\r\n+Capacity\r\n:10\r\n+Size\r\n:120\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:2\r\n+Expansion rate\r\n:3\r\n", "BF.INFO", "teng:PRB-02:c");
            c.Reply("*3\r\n#t\r\n#t\r\n-ERR non scaling filter is full\r\n", "BF.INSERT", "teng:PRB-02:ns", "CAPACITY", "2", "NONSCALING", "ITEMS", "a", "b", "c", "d");
            c.Reply("%5\r\n+Capacity\r\n:2\r\n+Size\r\n:104\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:2\r\n+Expansion rate\r\n_\r\n", "BF.INFO", "teng:PRB-02:ns");
            c.Reply("*105\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n", "BF.MADD", "teng:PRB-02:g", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15", "16", "17", "18", "19", "20", "21", "22", "23", "24", "25", "26", "27", "28", "29", "30", "31", "32", "33", "34", "35", "36", "37", "38", "39", "40", "41", "42", "43", "44", "45", "46", "47", "48", "49", "50", "51", "52", "53", "54", "55", "56", "57", "58", "59", "60", "61", "62", "63", "64", "65", "66", "67", "68", "69", "70", "71", "72", "73", "74", "75", "76", "77", "78", "79", "80", "81", "82", "83", "84", "85", "86", "87", "88", "89", "90", "91", "92", "93", "94", "95", "96", "97", "98", "99", "100", "101", "102", "103", "104", "105");
            c.Reply("%5\r\n+Capacity\r\n:300\r\n+Size\r\n:616\r\n+Number of filters\r\n:2\r\n+Number of items inserted\r\n:105\r\n+Expansion rate\r\n:2\r\n", "BF.INFO", "teng:PRB-02:g");
            c.Reply("+OK\r\n", "SET", "teng:PRB-02:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.ADD", "teng:PRB-02:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.MADD", "teng:PRB-02:s", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-03", "BloomExistsAsync", "BF.EXISTS and BF.MEXISTS answer membership, 0 for a missing key, and WRONGTYPE for other types");
            c.Reply("*3\r\n#t\r\n#t\r\n#t\r\n", "BF.MADD", "teng:PRB-03:k", "a", "b", "c");
            c.Reply("#t\r\n", "BF.EXISTS", "teng:PRB-03:k", "a");
            c.Reply("#f\r\n", "BF.EXISTS", "teng:PRB-03:k", "zz");
            c.Reply("*3\r\n#t\r\n#f\r\n#t\r\n", "BF.MEXISTS", "teng:PRB-03:k", "a", "zz", "c");
            c.Reply("#f\r\n", "BF.EXISTS", "teng:PRB-03:missing", "a");
            c.Reply("*2\r\n#f\r\n#f\r\n", "BF.MEXISTS", "teng:PRB-03:missing", "a", "b");
            c.Reply("+OK\r\n", "SET", "teng:PRB-03:s", "x");
            c.Reply("#f\r\n", "BF.EXISTS", "teng:PRB-03:s", "a");
            c.Reply("*1\r\n#f\r\n", "BF.MEXISTS", "teng:PRB-03:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-04", "BloomCardAsync", "BF.CARD counts added items across sub-filters and is 0 for a missing key");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-04:k", "0.01", "5");
            c.Reply("*12\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n", "BF.MADD", "teng:PRB-04:k", "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l");
            c.Reply(":12\r\n", "BF.CARD", "teng:PRB-04:k");
            c.Reply("#f\r\n", "BF.ADD", "teng:PRB-04:k", "a");
            c.Reply(":12\r\n", "BF.CARD", "teng:PRB-04:k");
            c.Reply(":0\r\n", "BF.CARD", "teng:PRB-04:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-04:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.CARD", "teng:PRB-04:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-05", "BloomInfoAsync", "BF.INFO reports every field or one, and errors for a missing key, other types, and unknown fields");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-05:k", "0.001", "1000");
            c.Reply("*2\r\n#t\r\n#t\r\n", "BF.MADD", "teng:PRB-05:k", "a", "b");
            c.Reply("%5\r\n+Capacity\r\n:1000\r\n+Size\r\n:2080\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:2\r\n+Expansion rate\r\n:2\r\n", "BF.INFO", "teng:PRB-05:k");
            c.Reply("%1\r\n+Capacity\r\n:1000\r\n", "BF.INFO", "teng:PRB-05:k", "CAPACITY");
            c.Reply("%1\r\n+Size\r\n:2080\r\n", "BF.INFO", "teng:PRB-05:k", "size");
            c.Reply("%1\r\n+Number of filters\r\n:1\r\n", "BF.INFO", "teng:PRB-05:k", "FILTERS");
            c.Reply("%1\r\n+Number of items inserted\r\n:2\r\n", "BF.INFO", "teng:PRB-05:k", "ITEMS");
            c.Reply("%1\r\n+Expansion rate\r\n:2\r\n", "BF.INFO", "teng:PRB-05:k", "EXPANSION");
            c.Reply("-Invalid information value\r\n", "BF.INFO", "teng:PRB-05:k", "BOGUS");
            c.Reply("-ERR not found\r\n", "BF.INFO", "teng:PRB-05:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-05:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.INFO", "teng:PRB-05:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-06", "BloomDebugAsync", "BF.DEBUG lists each sub-filter's size, hashes, capacity, and error ratio");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-06:k", "0.01", "4");
            c.Reply("*6\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n", "BF.MADD", "teng:PRB-06:k", "a", "b", "c", "d", "e", "f");
            c.Reply("*3\r\n$6\r\nsize:6\r\n$67\r\nbytes:8 bits:64 hashes:8 hashwidth:64 capacity:4 size:4 ratio:0.005\r\n$70\r\nbytes:16 bits:128 hashes:9 hashwidth:64 capacity:8 size:2 ratio:0.0025\r\n", "BF.DEBUG", "teng:PRB-06:k");
            c.Reply("-ERR not found\r\n", "BF.DEBUG", "teng:PRB-06:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-06:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.DEBUG", "teng:PRB-06:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-07", "BloomScanDumpAsync", "BF.SCANDUMP returns the header chunk, the data chunk, and the end marker, byte for byte");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-07:k", "0.1", "8");
            c.Reply("*3\r\n#t\r\n#t\r\n#t\r\n", "BF.MADD", "teng:PRB-07:k", "a", "b", "c");
            c.Reply("*2\r\n:1\r\n$73\r\n\u0003\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0001\u0000\u0000\u0000\u0005\u0000\u0000\u0000\u0002\u0000\u0000\u0000\u0008\u0000\u0000\u0000\u0000\u0000\u0000\u0000@\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0003\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u009A\u0099\u0099\u0099\u0099\u0099\u00A9?J\u00F7\u00D4\u009E\u00DE\u00F0\u0018@\u0005\u0000\u0000\u0000\u0008\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\r\n", "BF.SCANDUMP", "teng:PRB-07:k", "0");
            c.Reply("*2\r\n:9\r\n$8\r\n0D \u008C\u0010\u0092\u0001 \r\n", "BF.SCANDUMP", "teng:PRB-07:k", "1");
            c.Reply("*2\r\n:0\r\n$0\r\n\r\n", "BF.SCANDUMP", "teng:PRB-07:k", "10");
            c.Reply("-ERR not found\r\n", "BF.SCANDUMP", "teng:PRB-07:missing", "0");
            c.Reply("-Second argument must be numeric\r\n", "BF.SCANDUMP", "teng:PRB-07:k", "x");
            c.Reply("+OK\r\n", "SET", "teng:PRB-07:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.SCANDUMP", "teng:PRB-07:s", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-08", "BloomLoadChunkAsync", "BF.LOADCHUNK rejects malformed headers and data chunks and other types");
            c.Reply("-ERR received bad data\r\n", "BF.LOADCHUNK", "teng:PRB-08:k", "1", "xx");
            c.Reply(":0\r\n", "EXISTS", "teng:PRB-08:k");
            c.Reply("-ERR Second argument must be numeric\r\n", "BF.LOADCHUNK", "teng:PRB-08:k", "x", "xx");
            c.Reply("+OK\r\n", "BF.RESERVE", "teng:PRB-08:r", "0.1", "8");
            c.Reply("+OK\r\n", "BF.LOADCHUNK", "teng:PRB-08:r", "5", "abc");
            c.Reply("+OK\r\n", "SET", "teng:PRB-08:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.LOADCHUNK", "teng:PRB-08:s", "1", "xx");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BF.LOADCHUNK", "teng:PRB-08:s", "9", "xx");
            cases.Add(c);
        }
    }
}
