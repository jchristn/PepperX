namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Probabilistic.ICountMinEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:PRB-&lt;nn&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b.
    /// </summary>
    internal static class CountMinEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-PRB-19", "CountMinInitAsync", "CMS.INITBYDIM and CMS.INITBYPROB size the sketch as Redis does, refuse existing keys, and report TYPE CMSk-TYPE");
            c.Reply("+OK\r\n", "CMS.INITBYDIM", "teng:PRB-19:d", "10", "3");
            c.Reply("%4\r\n+width\r\n:10\r\n+depth\r\n:3\r\n+count\r\n:0\r\n+cell_size\r\n:4\r\n", "CMS.INFO", "teng:PRB-19:d");
            c.Reply("+CMSk-TYPE\r\n", "TYPE", "teng:PRB-19:d");
            c.Reply("-CMS: key already exists\r\n", "CMS.INITBYDIM", "teng:PRB-19:d", "10", "3");
            c.Reply("+OK\r\n", "CMS.INITBYPROB", "teng:PRB-19:p", "0.001", "0.01");
            c.Reply("%4\r\n+width\r\n:2000\r\n+depth\r\n:7\r\n+count\r\n:0\r\n+cell_size\r\n:4\r\n", "CMS.INFO", "teng:PRB-19:p");
            c.Reply("-CMS: invalid width\r\n", "CMS.INITBYDIM", "teng:PRB-19:z", "0", "3");
            c.Reply("-CMS: invalid overestimation value\r\n", "CMS.INITBYPROB", "teng:PRB-19:z", "2", "0.01");
            c.Reply("-CMS: invalid prob value\r\n", "CMS.INITBYPROB", "teng:PRB-19:z", "0.01", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:PRB-19:z");
            c.Reply("+OK\r\n", "SET", "teng:PRB-19:s", "x");
            c.Reply("-CMS: key already exists\r\n", "CMS.INITBYDIM", "teng:PRB-19:s", "10", "3");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-20", "CountMinIncrementAsync", "CMS.INCRBY returns the new estimates and refuses missing keys, bad increments, and other types");
            c.Reply("+OK\r\n", "CMS.INITBYDIM", "teng:PRB-20:k", "20", "4");
            c.Reply("*2\r\n:1\r\n:5\r\n", "CMS.INCRBY", "teng:PRB-20:k", "a", "1", "b", "5");
            c.Reply("*2\r\n:3\r\n:6\r\n", "CMS.INCRBY", "teng:PRB-20:k", "a", "2", "a", "3");
            c.Reply("%4\r\n+width\r\n:20\r\n+depth\r\n:4\r\n+count\r\n:11\r\n+cell_size\r\n:4\r\n", "CMS.INFO", "teng:PRB-20:k");
            c.Reply("-CMS: Cannot parse number\r\n", "CMS.INCRBY", "teng:PRB-20:k", "a", "x");
            c.Reply("*1\r\n:5\r\n", "CMS.INCRBY", "teng:PRB-20:k", "a", "-1");
            c.Reply("-CMS: key does not exist\r\n", "CMS.INCRBY", "teng:PRB-20:missing", "a", "1");
            c.Reply("+OK\r\n", "SET", "teng:PRB-20:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CMS.INCRBY", "teng:PRB-20:s", "a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-21", "CountMinQueryAsync", "CMS.QUERY returns estimates (0 for unseen items) and errors for a missing key");
            c.Reply("+OK\r\n", "CMS.INITBYDIM", "teng:PRB-21:k", "100", "5");
            c.Reply("*2\r\n:10\r\n:3\r\n", "CMS.INCRBY", "teng:PRB-21:k", "a", "10", "b", "3");
            c.Reply("*3\r\n:10\r\n:3\r\n:0\r\n", "CMS.QUERY", "teng:PRB-21:k", "a", "b", "c");
            c.Reply("-CMS: key does not exist\r\n", "CMS.QUERY", "teng:PRB-21:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:PRB-21:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CMS.QUERY", "teng:PRB-21:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-22", "CountMinMergeAsync", "CMS.MERGE sums sources with and without weights into an existing destination and refuses mismatched or missing sketches");
            c.Reply("+OK\r\n", "CMS.INITBYDIM", "teng:PRB-22:a", "10", "3");
            c.Reply("+OK\r\n", "CMS.INITBYDIM", "teng:PRB-22:b", "10", "3");
            c.Reply("+OK\r\n", "CMS.INITBYDIM", "teng:PRB-22:d", "10", "3");
            c.Reply("*1\r\n:2\r\n", "CMS.INCRBY", "teng:PRB-22:a", "x", "2");
            c.Reply("*2\r\n:3\r\n:1\r\n", "CMS.INCRBY", "teng:PRB-22:b", "x", "3", "y", "1");
            c.Reply("+OK\r\n", "CMS.MERGE", "teng:PRB-22:d", "2", "teng:PRB-22:a", "teng:PRB-22:b");
            c.Reply("*2\r\n:5\r\n:1\r\n", "CMS.QUERY", "teng:PRB-22:d", "x", "y");
            c.Reply("+OK\r\n", "CMS.MERGE", "teng:PRB-22:d", "2", "teng:PRB-22:a", "teng:PRB-22:b", "WEIGHTS", "2", "3");
            c.Reply("*2\r\n:13\r\n:3\r\n", "CMS.QUERY", "teng:PRB-22:d", "x", "y");
            c.Reply("+OK\r\n", "CMS.MERGE", "teng:PRB-22:d", "2", "teng:PRB-22:d", "teng:PRB-22:a");
            c.Reply("*1\r\n:15\r\n", "CMS.QUERY", "teng:PRB-22:d", "x");
            c.Reply("+OK\r\n", "CMS.INITBYDIM", "teng:PRB-22:w", "5", "3");
            c.Reply("-CMS: width/depth is not equal\r\n", "CMS.MERGE", "teng:PRB-22:d", "1", "teng:PRB-22:w");
            c.Reply("-CMS: key does not exist\r\n", "CMS.MERGE", "teng:PRB-22:new", "1", "teng:PRB-22:a");
            c.Reply("-CMS: key does not exist\r\n", "CMS.MERGE", "teng:PRB-22:d", "1", "teng:PRB-22:missing");
            c.Reply("-CMS: wrong number of keys\r\n", "CMS.MERGE", "teng:PRB-22:d", "2", "teng:PRB-22:a");
            c.Reply("-CMS: invalid weight value\r\n", "CMS.MERGE", "teng:PRB-22:d", "1", "teng:PRB-22:a", "WEIGHTS", "x");
            c.Reply("+OK\r\n", "SET", "teng:PRB-22:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CMS.MERGE", "teng:PRB-22:d", "1", "teng:PRB-22:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-23", "CountMinInfoAsync", "CMS.INFO reports width, depth, and count");
            c.Reply("+OK\r\n", "CMS.INITBYPROB", "teng:PRB-23:k", "0.01", "0.001");
            c.Reply("*1\r\n:7\r\n", "CMS.INCRBY", "teng:PRB-23:k", "a", "7");
            c.Reply("%4\r\n+width\r\n:200\r\n+depth\r\n:10\r\n+count\r\n:7\r\n+cell_size\r\n:4\r\n", "CMS.INFO", "teng:PRB-23:k");
            c.Reply("-CMS: key does not exist\r\n", "CMS.INFO", "teng:PRB-23:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-23:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "CMS.INFO", "teng:PRB-23:s");
            cases.Add(c);
        }
    }
}
