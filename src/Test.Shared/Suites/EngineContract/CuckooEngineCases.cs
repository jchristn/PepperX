namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Probabilistic.ICuckooEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:PRB-&lt;nn&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b.
    /// </summary>
    internal static class CuckooEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-PRB-09", "CuckooReserveAsync", "CF.RESERVE creates a filter with bucket size, iterations, and expansion, refuses existing keys, and reports TYPE MBbloomCF");
            c.Reply("+OK\r\n", "CF.RESERVE", "teng:PRB-09:c", "100");
            c.Reply("-ERR item exists\r\n", "CF.RESERVE", "teng:PRB-09:c", "100");
            c.Reply("+MBbloomCF\r\n", "TYPE", "teng:PRB-09:c");
            c.Reply("%8\r\n+Size\r\n:184\r\n+Number of buckets\r\n:64\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:0\r\n+Number of items deleted\r\n:0\r\n+Bucket size\r\n:2\r\n+Expansion rate\r\n:1\r\n+Max iterations\r\n:20\r\n", "CF.INFO", "teng:PRB-09:c");
            c.Reply("+OK\r\n", "CF.RESERVE", "teng:PRB-09:o", "1000", "BUCKETSIZE", "4", "MAXITERATIONS", "50", "EXPANSION", "2");
            c.Reply("%8\r\n+Size\r\n:1080\r\n+Number of buckets\r\n:256\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:0\r\n+Number of items deleted\r\n:0\r\n+Bucket size\r\n:4\r\n+Expansion rate\r\n:2\r\n+Max iterations\r\n:50\r\n", "CF.INFO", "teng:PRB-09:o");
            c.Reply("-Capacity must be in the range [2 * BUCKETSIZE, 1073741824]\r\n", "CF.RESERVE", "teng:PRB-09:z", "1");
            c.Reply("+OK\r\n", "SET", "teng:PRB-09:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CF.RESERVE", "teng:PRB-09:s", "100");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-10", "CuckooAddAsync", "CF.ADD, CF.ADDNX, CF.INSERT, and CF.INSERTNX add items, create filters, and honor NOCREATE and CAPACITY");
            c.Reply("#t\r\n", "CF.ADD", "teng:PRB-10:a", "x");
            c.Reply("#t\r\n", "CF.ADD", "teng:PRB-10:a", "x");
            c.Reply("#f\r\n", "CF.ADDNX", "teng:PRB-10:a", "x");
            c.Reply("#t\r\n", "CF.ADDNX", "teng:PRB-10:a", "y");
            c.Reply("*2\r\n#t\r\n#t\r\n", "CF.INSERT", "teng:PRB-10:a", "ITEMS", "x", "z");
            c.Reply("*2\r\n:0\r\n:1\r\n", "CF.INSERTNX", "teng:PRB-10:a", "ITEMS", "x", "w");
            c.Reply(":3\r\n", "CF.COUNT", "teng:PRB-10:a", "x");
            c.Reply("%8\r\n+Size\r\n:1080\r\n+Number of buckets\r\n:512\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:6\r\n+Number of items deleted\r\n:0\r\n+Bucket size\r\n:2\r\n+Expansion rate\r\n:1\r\n+Max iterations\r\n:20\r\n", "CF.INFO", "teng:PRB-10:a");
            c.Reply("-ERR not found\r\n", "CF.INSERT", "teng:PRB-10:m", "NOCREATE", "ITEMS", "q");
            c.Reply(":0\r\n", "EXISTS", "teng:PRB-10:m");
            c.Reply("*2\r\n#t\r\n#t\r\n", "CF.INSERT", "teng:PRB-10:c", "CAPACITY", "50", "ITEMS", "a", "b");
            c.Reply("%8\r\n+Size\r\n:120\r\n+Number of buckets\r\n:32\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:2\r\n+Number of items deleted\r\n:0\r\n+Bucket size\r\n:2\r\n+Expansion rate\r\n:1\r\n+Max iterations\r\n:20\r\n", "CF.INFO", "teng:PRB-10:c");
            c.Reply("*3\r\n:1\r\n:0\r\n:1\r\n", "CF.INSERTNX", "teng:PRB-10:d", "CAPACITY", "8", "ITEMS", "a", "a", "b");
            c.Reply("+OK\r\n", "SET", "teng:PRB-10:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CF.ADD", "teng:PRB-10:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CF.INSERT", "teng:PRB-10:s", "ITEMS", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-11", "CuckooExistsAsync", "CF.EXISTS and CF.MEXISTS answer membership, 0 for a missing key");
            c.Reply("*2\r\n#t\r\n#t\r\n", "CF.INSERT", "teng:PRB-11:k", "ITEMS", "a", "b");
            c.Reply("#t\r\n", "CF.EXISTS", "teng:PRB-11:k", "a");
            c.Reply("#f\r\n", "CF.EXISTS", "teng:PRB-11:k", "zz");
            c.Reply("*3\r\n#t\r\n#f\r\n#t\r\n", "CF.MEXISTS", "teng:PRB-11:k", "a", "zz", "b");
            c.Reply("#f\r\n", "CF.EXISTS", "teng:PRB-11:missing", "a");
            c.Reply("*1\r\n#f\r\n", "CF.MEXISTS", "teng:PRB-11:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:PRB-11:s", "x");
            c.Reply("#f\r\n", "CF.EXISTS", "teng:PRB-11:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-12", "CuckooCountAsync", "CF.COUNT counts duplicate adds and is 0 for missing keys and items");
            c.Reply("#t\r\n", "CF.ADD", "teng:PRB-12:k", "a");
            c.Reply("#t\r\n", "CF.ADD", "teng:PRB-12:k", "a");
            c.Reply("#t\r\n", "CF.ADD", "teng:PRB-12:k", "a");
            c.Reply(":3\r\n", "CF.COUNT", "teng:PRB-12:k", "a");
            c.Reply(":0\r\n", "CF.COUNT", "teng:PRB-12:k", "b");
            c.Reply(":0\r\n", "CF.COUNT", "teng:PRB-12:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:PRB-12:s", "x");
            c.Reply(":0\r\n", "CF.COUNT", "teng:PRB-12:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-13", "CuckooDeleteAsync", "CF.DEL removes one copy of an item, reports 0 for an absent item, and errors for a missing key");
            c.Reply("#t\r\n", "CF.ADD", "teng:PRB-13:k", "a");
            c.Reply("#t\r\n", "CF.ADD", "teng:PRB-13:k", "a");
            c.Reply("#t\r\n", "CF.DEL", "teng:PRB-13:k", "a");
            c.Reply(":1\r\n", "CF.COUNT", "teng:PRB-13:k", "a");
            c.Reply("#t\r\n", "CF.DEL", "teng:PRB-13:k", "a");
            c.Reply("#f\r\n", "CF.DEL", "teng:PRB-13:k", "a");
            c.Reply("%8\r\n+Size\r\n:1080\r\n+Number of buckets\r\n:512\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:0\r\n+Number of items deleted\r\n:2\r\n+Bucket size\r\n:2\r\n+Expansion rate\r\n:1\r\n+Max iterations\r\n:20\r\n", "CF.INFO", "teng:PRB-13:k");
            c.Reply(":1\r\n", "EXISTS", "teng:PRB-13:k");
            c.Reply("-Not found\r\n", "CF.DEL", "teng:PRB-13:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:PRB-13:s", "x");
            c.Reply("-Not found\r\n", "CF.DEL", "teng:PRB-13:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-14", "CuckooCompactAsync", "CF.COMPACT keeps the filter's answers");
            c.Reply("+OK\r\n", "CF.RESERVE", "teng:PRB-14:k", "4", "BUCKETSIZE", "1", "EXPANSION", "1");
            c.Reply("*8\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n", "CF.INSERT", "teng:PRB-14:k", "ITEMS", "a", "b", "c", "d", "e", "f", "g", "h");
            c.Reply("#t\r\n", "CF.DEL", "teng:PRB-14:k", "a");
            c.Reply("#t\r\n", "CF.DEL", "teng:PRB-14:k", "b");
            c.Reply("+OK\r\n", "CF.COMPACT", "teng:PRB-14:k");
            c.Reply("%8\r\n+Size\r\n:80\r\n+Number of buckets\r\n:4\r\n+Number of filters\r\n:2\r\n+Number of items inserted\r\n:6\r\n+Number of items deleted\r\n:0\r\n+Bucket size\r\n:1\r\n+Expansion rate\r\n:1\r\n+Max iterations\r\n:20\r\n", "CF.INFO", "teng:PRB-14:k");
            c.Reply("*6\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n#t\r\n", "CF.MEXISTS", "teng:PRB-14:k", "c", "d", "e", "f", "g", "h");
            c.Reply("-Cuckoo filter was not found\r\n", "CF.COMPACT", "teng:PRB-14:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-14:s", "x");
            c.Reply("-Cuckoo filter was not found\r\n", "CF.COMPACT", "teng:PRB-14:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-15", "CuckooInfoAsync", "CF.INFO reports Redis's fields in order, and errors for a missing key and other types");
            c.Reply("+OK\r\n", "CF.RESERVE", "teng:PRB-15:k", "500", "BUCKETSIZE", "3");
            c.Reply("*3\r\n#t\r\n#t\r\n#t\r\n", "CF.INSERT", "teng:PRB-15:k", "ITEMS", "a", "b", "c");
            c.Reply("#t\r\n", "CF.DEL", "teng:PRB-15:k", "b");
            c.Reply("%8\r\n+Size\r\n:824\r\n+Number of buckets\r\n:256\r\n+Number of filters\r\n:1\r\n+Number of items inserted\r\n:2\r\n+Number of items deleted\r\n:1\r\n+Bucket size\r\n:3\r\n+Expansion rate\r\n:1\r\n+Max iterations\r\n:20\r\n", "CF.INFO", "teng:PRB-15:k");
            c.Reply("-ERR not found\r\n", "CF.INFO", "teng:PRB-15:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-15:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CF.INFO", "teng:PRB-15:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-16", "CuckooDebugAsync", "CF.DEBUG summarizes the filter");
            c.Reply("+OK\r\n", "CF.RESERVE", "teng:PRB-16:k", "64");
            c.Reply("*3\r\n#t\r\n#t\r\n#t\r\n", "CF.INSERT", "teng:PRB-16:k", "ITEMS", "a", "b", "c");
            c.Reply("$78\r\nbktsize:2 buckets:32 items:3 deletes:0 filters:1 max_iterations:20 expansion:1\r\n", "CF.DEBUG", "teng:PRB-16:k");
            c.Reply("-ERR not found\r\n", "CF.DEBUG", "teng:PRB-16:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-16:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CF.DEBUG", "teng:PRB-16:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-17", "CuckooScanDumpAsync", "CF.SCANDUMP returns the header chunk, the bucket chunks, and the end marker, byte for byte");
            c.Reply("+OK\r\n", "CF.RESERVE", "teng:PRB-17:k", "4", "BUCKETSIZE", "2");
            c.Reply("*2\r\n#t\r\n#t\r\n", "CF.INSERT", "teng:PRB-17:k", "ITEMS", "a", "b");
            c.Reply("*2\r\n:1\r\n$38\r\n\u0002\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0002\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0002\u0000\u0014\u0000\u0001\u0000\r\n", "CF.SCANDUMP", "teng:PRB-17:k", "0");
            c.Reply("*2\r\n:5\r\n$4\r\n\u0000\u0000\u00C4\u0010\r\n", "CF.SCANDUMP", "teng:PRB-17:k", "1");
            c.Reply("*2\r\n:0\r\n_\r\n", "CF.SCANDUMP", "teng:PRB-17:k", "9");
            c.Reply("*2\r\n:0\r\n_\r\n", "CF.SCANDUMP", "teng:PRB-17:k", "17");
            c.Reply("-ERR not found\r\n", "CF.SCANDUMP", "teng:PRB-17:missing", "0");
            c.Reply("+OK\r\n", "SET", "teng:PRB-17:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CF.SCANDUMP", "teng:PRB-17:s", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-18", "CuckooLoadChunkAsync", "CF.LOADCHUNK rejects malformed headers and data chunks and other types");
            c.Reply("-Invalid header\r\n", "CF.LOADCHUNK", "teng:PRB-18:k", "1", "xx");
            c.Reply(":0\r\n", "EXISTS", "teng:PRB-18:k");
            c.Reply("-Invalid position\r\n", "CF.LOADCHUNK", "teng:PRB-18:k", "x", "xx");
            c.Reply("+OK\r\n", "CF.RESERVE", "teng:PRB-18:r", "4");
            c.Reply("+OK\r\n", "CF.LOADCHUNK", "teng:PRB-18:r", "5", "abc");
            c.Reply("+OK\r\n", "SET", "teng:PRB-18:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CF.LOADCHUNK", "teng:PRB-18:s", "1", "xx");
            cases.Add(c);
        }
    }
}
