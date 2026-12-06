namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Probabilistic.ITopKEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:PRB-&lt;nn&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b.
    /// </summary>
    internal static class TopKEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-PRB-24", "TopKReserveAsync", "TOPK.RESERVE takes defaults and explicit dimensions, refuses existing keys, and reports TYPE TopK-TYPE");
            c.Reply("+OK\r\n", "TOPK.RESERVE", "teng:PRB-24:k", "3");
            c.Reply("%4\r\n+k\r\n:3\r\n+width\r\n:8\r\n+depth\r\n:7\r\n+decay\r\n,0.9\r\n", "TOPK.INFO", "teng:PRB-24:k");
            c.Reply("+TopK-TYPE\r\n", "TYPE", "teng:PRB-24:k");
            c.Reply("-TopK: key already exists\r\n", "TOPK.RESERVE", "teng:PRB-24:k", "3");
            c.Reply("+OK\r\n", "TOPK.RESERVE", "teng:PRB-24:e", "2", "50", "4", "0.8");
            c.Reply("%4\r\n+k\r\n:2\r\n+width\r\n:50\r\n+depth\r\n:4\r\n+decay\r\n,0.8\r\n", "TOPK.INFO", "teng:PRB-24:e");
            c.Reply("-TopK: invalid k\r\n", "TOPK.RESERVE", "teng:PRB-24:z", "0");
            c.Reply("-TopK: invalid decay value. must be '<= 1' & '> 0'\r\n", "TOPK.RESERVE", "teng:PRB-24:z", "2", "50", "4", "2");
            c.Reply(":0\r\n", "EXISTS", "teng:PRB-24:z");
            c.Reply("+OK\r\n", "SET", "teng:PRB-24:s", "x");
            c.Reply("-TopK: key already exists\r\n", "TOPK.RESERVE", "teng:PRB-24:s", "3");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-25", "TopKAddAsync", "TOPK.ADD and TOPK.INCRBY report expelled items and refuse missing keys and bad increments");
            c.Reply("+OK\r\n", "TOPK.RESERVE", "teng:PRB-25:k", "2", "50", "5", "0.9");
            c.Reply("*3\r\n_\r\n_\r\n_\r\n", "TOPK.ADD", "teng:PRB-25:k", "a", "b", "a");
            c.Reply("*1\r\n$1\r\nb\r\n", "TOPK.ADD", "teng:PRB-25:k", "c");
            c.Reply("*1\r\n_\r\n", "TOPK.INCRBY", "teng:PRB-25:k", "c", "10");
            c.Reply("*4\r\n$1\r\nc\r\n:11\r\n$1\r\na\r\n:2\r\n", "TOPK.LIST", "teng:PRB-25:k", "WITHCOUNT");
            c.Reply("*1\r\n-TopK: increment must be an integer greater or equal to 0                            and smaller or equal to 100,000\r\n", "TOPK.INCRBY", "teng:PRB-25:k", "d", "x");
            c.Reply("*1\r\n_\r\n", "TOPK.INCRBY", "teng:PRB-25:k", "d", "0");
            c.Reply("-TopK: key does not exist\r\n", "TOPK.ADD", "teng:PRB-25:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:PRB-25:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TOPK.ADD", "teng:PRB-25:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-26", "TopKQueryAsync", "TOPK.QUERY says which items are in the top list");
            c.Reply("+OK\r\n", "TOPK.RESERVE", "teng:PRB-26:k", "2", "50", "5", "0.9");
            c.Reply("*4\r\n_\r\n_\r\n_\r\n$1\r\nb\r\n", "TOPK.ADD", "teng:PRB-26:k", "a", "a", "b", "c");
            c.Reply("*4\r\n#t\r\n#f\r\n#t\r\n#f\r\n", "TOPK.QUERY", "teng:PRB-26:k", "a", "b", "c", "zz");
            c.Reply("-TopK: key does not exist\r\n", "TOPK.QUERY", "teng:PRB-26:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:PRB-26:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TOPK.QUERY", "teng:PRB-26:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-27", "TopKCountAsync", "TOPK.COUNT returns estimated counts");
            c.Reply("+OK\r\n", "TOPK.RESERVE", "teng:PRB-27:k", "3", "50", "5", "0.9");
            c.Reply("*2\r\n_\r\n_\r\n", "TOPK.INCRBY", "teng:PRB-27:k", "a", "5", "b", "2");
            c.Reply("*3\r\n:5\r\n:2\r\n:0\r\n", "TOPK.COUNT", "teng:PRB-27:k", "a", "b", "zz");
            c.Reply("-TopK: key does not exist\r\n", "TOPK.COUNT", "teng:PRB-27:missing", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-28", "TopKListAsync", "TOPK.LIST lists the heap from highest count, with and without counts");
            c.Reply("+OK\r\n", "TOPK.RESERVE", "teng:PRB-28:k", "3", "50", "5", "0.9");
            c.Reply("*4\r\n_\r\n_\r\n_\r\n$1\r\nc\r\n", "TOPK.INCRBY", "teng:PRB-28:k", "a", "5", "b", "9", "c", "1", "d", "3");
            c.Reply("*3\r\n$1\r\nb\r\n$1\r\na\r\n$1\r\nd\r\n", "TOPK.LIST", "teng:PRB-28:k");
            c.Reply("*6\r\n$1\r\nb\r\n:9\r\n$1\r\na\r\n:5\r\n$1\r\nd\r\n:3\r\n", "TOPK.LIST", "teng:PRB-28:k", "WITHCOUNT");
            c.Reply("-WITHCOUNT keyword expected\r\n", "TOPK.LIST", "teng:PRB-28:k", "BOGUS");
            c.Reply("-TopK: key does not exist\r\n", "TOPK.LIST", "teng:PRB-28:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-28:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TOPK.LIST", "teng:PRB-28:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-29", "TopKInfoAsync", "TOPK.INFO reports k, width, depth, and decay");
            c.Reply("+OK\r\n", "TOPK.RESERVE", "teng:PRB-29:k", "4", "16", "3", "0.5");
            c.Reply("%4\r\n+k\r\n:4\r\n+width\r\n:16\r\n+depth\r\n:3\r\n+decay\r\n,0.5\r\n", "TOPK.INFO", "teng:PRB-29:k");
            c.Reply("-TopK: key does not exist\r\n", "TOPK.INFO", "teng:PRB-29:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-29:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TOPK.INFO", "teng:PRB-29:s");
            cases.Add(c);
        }
    }
}
