namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Probabilistic.ITDigestEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:PRB-&lt;nn&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b.
    /// </summary>
    internal static class TDigestEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-PRB-30", "TDigestCreateAsync", "TDIGEST.CREATE takes a default or explicit compression, refuses existing keys, and reports TYPE TDIS-TYPE");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-30:k");
            c.Reply("%9\r\n+Compression\r\n:100\r\n+Capacity\r\n:610\r\n+Merged nodes\r\n:0\r\n+Unmerged nodes\r\n:0\r\n+Merged weight\r\n:0\r\n+Unmerged weight\r\n:0\r\n+Observations\r\n:0\r\n+Total compressions\r\n:0\r\n+Memory usage\r\n:9840\r\n", "TDIGEST.INFO", "teng:PRB-30:k");
            c.Reply("+TDIS-TYPE\r\n", "TYPE", "teng:PRB-30:k");
            c.Reply("-ERR T-Digest: key already exists\r\n", "TDIGEST.CREATE", "teng:PRB-30:k");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-30:c", "COMPRESSION", "50");
            c.Reply("%9\r\n+Compression\r\n:50\r\n+Capacity\r\n:310\r\n+Merged nodes\r\n:0\r\n+Unmerged nodes\r\n:0\r\n+Merged weight\r\n:0\r\n+Unmerged weight\r\n:0\r\n+Observations\r\n:0\r\n+Total compressions\r\n:0\r\n+Memory usage\r\n:5040\r\n", "TDIGEST.INFO", "teng:PRB-30:c");
            c.Reply("-ERR T-Digest: compression parameter needs to be a positive integer\r\n", "TDIGEST.CREATE", "teng:PRB-30:z", "COMPRESSION", "0");
            c.Reply("-ERR T-Digest: error parsing compression parameter\r\n", "TDIGEST.CREATE", "teng:PRB-30:z", "COMPRESSION", "x");
            c.Reply(":0\r\n", "EXISTS", "teng:PRB-30:z");
            c.Reply("+OK\r\n", "SET", "teng:PRB-30:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TDIGEST.CREATE", "teng:PRB-30:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-31", "TDigestResetAsync", "TDIGEST.RESET empties the digest and keeps its compression");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-31:k", "COMPRESSION", "80");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-31:k", "1", "2", "3");
            c.Reply("+OK\r\n", "TDIGEST.RESET", "teng:PRB-31:k");
            c.Reply("%9\r\n+Compression\r\n:80\r\n+Capacity\r\n:490\r\n+Merged nodes\r\n:0\r\n+Unmerged nodes\r\n:0\r\n+Merged weight\r\n:0\r\n+Unmerged weight\r\n:0\r\n+Observations\r\n:0\r\n+Total compressions\r\n:0\r\n+Memory usage\r\n:7920\r\n", "TDIGEST.INFO", "teng:PRB-31:k");
            c.Reply(",nan\r\n", "TDIGEST.MIN", "teng:PRB-31:k");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.RESET", "teng:PRB-31:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-31:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TDIGEST.RESET", "teng:PRB-31:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-32", "TDigestAddAsync", "TDIGEST.ADD adds observations and refuses non-numbers, NaN, and missing keys");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-32:k");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-32:k", "1.5", "2.5", "-3", "1e3");
            c.Reply("%9\r\n+Compression\r\n:100\r\n+Capacity\r\n:610\r\n+Merged nodes\r\n:0\r\n+Unmerged nodes\r\n:4\r\n+Merged weight\r\n:0\r\n+Unmerged weight\r\n:4\r\n+Observations\r\n:4\r\n+Total compressions\r\n:0\r\n+Memory usage\r\n:9840\r\n", "TDIGEST.INFO", "teng:PRB-32:k");
            c.Reply("-ERR T-Digest: error parsing val parameter\r\n", "TDIGEST.ADD", "teng:PRB-32:k", "x");
            c.Reply("-ERR T-Digest: error parsing val parameter\r\n", "TDIGEST.ADD", "teng:PRB-32:k", "nan");
            c.Reply("-ERR T-Digest: val parameter needs to be a finite number\r\n", "TDIGEST.ADD", "teng:PRB-32:k", "inf");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.ADD", "teng:PRB-32:missing", "1");
            c.Reply("+OK\r\n", "SET", "teng:PRB-32:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TDIGEST.ADD", "teng:PRB-32:s", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-33", "TDigestMergeAsync", "TDIGEST.MERGE creates or merges into the destination, with COMPRESSION and OVERRIDE");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-33:a");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-33:b", "COMPRESSION", "200");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-33:a", "1", "2", "3");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-33:b", "10", "20");
            c.Reply("+OK\r\n", "TDIGEST.MERGE", "teng:PRB-33:d", "2", "teng:PRB-33:a", "teng:PRB-33:b");
            c.Reply("%9\r\n+Compression\r\n:200\r\n+Capacity\r\n:1210\r\n+Merged nodes\r\n:3\r\n+Unmerged nodes\r\n:2\r\n+Merged weight\r\n:3\r\n+Unmerged weight\r\n:2\r\n+Observations\r\n:5\r\n+Total compressions\r\n:1\r\n+Memory usage\r\n:19440\r\n", "TDIGEST.INFO", "teng:PRB-33:d");
            c.Reply(",20\r\n", "TDIGEST.MAX", "teng:PRB-33:d");
            c.Reply("+OK\r\n", "TDIGEST.MERGE", "teng:PRB-33:d", "1", "teng:PRB-33:a");
            c.Reply("%9\r\n+Compression\r\n:200\r\n+Capacity\r\n:1210\r\n+Merged nodes\r\n:5\r\n+Unmerged nodes\r\n:3\r\n+Merged weight\r\n:5\r\n+Unmerged weight\r\n:3\r\n+Observations\r\n:8\r\n+Total compressions\r\n:1\r\n+Memory usage\r\n:19440\r\n", "TDIGEST.INFO", "teng:PRB-33:d");
            c.Reply("+OK\r\n", "TDIGEST.MERGE", "teng:PRB-33:d", "1", "teng:PRB-33:a", "OVERRIDE");
            c.Reply("%9\r\n+Compression\r\n:100\r\n+Capacity\r\n:610\r\n+Merged nodes\r\n:0\r\n+Unmerged nodes\r\n:3\r\n+Merged weight\r\n:0\r\n+Unmerged weight\r\n:3\r\n+Observations\r\n:3\r\n+Total compressions\r\n:0\r\n+Memory usage\r\n:9840\r\n", "TDIGEST.INFO", "teng:PRB-33:d");
            c.Reply("+OK\r\n", "TDIGEST.MERGE", "teng:PRB-33:e", "2", "teng:PRB-33:a", "teng:PRB-33:b", "COMPRESSION", "40");
            c.Reply("%9\r\n+Compression\r\n:40\r\n+Capacity\r\n:250\r\n+Merged nodes\r\n:3\r\n+Unmerged nodes\r\n:2\r\n+Merged weight\r\n:3\r\n+Unmerged weight\r\n:2\r\n+Observations\r\n:5\r\n+Total compressions\r\n:1\r\n+Memory usage\r\n:4080\r\n", "TDIGEST.INFO", "teng:PRB-33:e");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.MERGE", "teng:PRB-33:d", "1", "teng:PRB-33:missing");
            c.Reply("-ERR wrong number of arguments for 'tdigest.merge' command\r\n", "TDIGEST.MERGE", "teng:PRB-33:d", "3", "teng:PRB-33:a");
            c.Reply("+OK\r\n", "SET", "teng:PRB-33:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TDIGEST.MERGE", "teng:PRB-33:d", "1", "teng:PRB-33:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-34", "TDigestMinAsync", "TDIGEST.MIN returns the smallest observation, nan when empty");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-34:k");
            c.Reply(",nan\r\n", "TDIGEST.MIN", "teng:PRB-34:k");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-34:k", "5", "-2.25", "9");
            c.Reply(",-2.25\r\n", "TDIGEST.MIN", "teng:PRB-34:k");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.MIN", "teng:PRB-34:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-34:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TDIGEST.MIN", "teng:PRB-34:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-35", "TDigestMaxAsync", "TDIGEST.MAX returns the largest observation, nan when empty");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-35:k");
            c.Reply(",nan\r\n", "TDIGEST.MAX", "teng:PRB-35:k");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-35:k", "5", "-2.25", "9.125");
            c.Reply(",9.125\r\n", "TDIGEST.MAX", "teng:PRB-35:k");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.MAX", "teng:PRB-35:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-36", "TDigestQuantileAsync", "TDIGEST.QUANTILE interpolates at the edges and inside");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-36:k");
            c.Reply("*1\r\n,nan\r\n", "TDIGEST.QUANTILE", "teng:PRB-36:k", "0.5");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-36:k", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10");
            c.Reply("*7\r\n,1\r\n,2\r\n,3\r\n,6\r\n,8\r\n,10\r\n,10\r\n", "TDIGEST.QUANTILE", "teng:PRB-36:k", "0", "0.1", "0.25", "0.5", "0.75", "0.99", "1");
            c.Reply("-ERR T-Digest: quantile should be in [0,1]\r\n", "TDIGEST.QUANTILE", "teng:PRB-36:k", "1.5");
            c.Reply("-ERR T-Digest: error parsing quantile\r\n", "TDIGEST.QUANTILE", "teng:PRB-36:k", "x");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.QUANTILE", "teng:PRB-36:missing", "0.5");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-37", "TDigestCdfAsync", "TDIGEST.CDF estimates the fraction at or below values");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-37:k");
            c.Reply("*1\r\n,nan\r\n", "TDIGEST.CDF", "teng:PRB-37:k", "1");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-37:k", "1", "2", "2", "3", "4", "5");
            c.Reply("*6\r\n,0\r\n,0.08333333333333333\r\n,0.3333333333333333\r\n,0.5\r\n,0.9166666666666666\r\n,1\r\n", "TDIGEST.CDF", "teng:PRB-37:k", "0", "1", "2", "2.5", "5", "6");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.CDF", "teng:PRB-37:missing", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-38", "TDigestRankAsync", "TDIGEST.RANK estimates ranks, -1 below and count above the range");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-38:k");
            c.Reply("*1\r\n:-2\r\n", "TDIGEST.RANK", "teng:PRB-38:k", "1");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-38:k", "10", "20", "30", "40", "50");
            c.Reply("*5\r\n:-1\r\n:0\r\n:2\r\n:4\r\n:5\r\n", "TDIGEST.RANK", "teng:PRB-38:k", "0", "10", "25", "50", "60");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.RANK", "teng:PRB-38:missing", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-39", "TDigestRevRankAsync", "TDIGEST.REVRANK estimates reverse ranks");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-39:k");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-39:k", "10", "20", "30", "40", "50");
            c.Reply("*5\r\n:5\r\n:4\r\n:3\r\n:0\r\n:-1\r\n", "TDIGEST.REVRANK", "teng:PRB-39:k", "0", "10", "25", "50", "60");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.REVRANK", "teng:PRB-39:missing", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-40", "TDigestByRankAsync", "TDIGEST.BYRANK returns the value at ranks, inf past the end");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-40:k");
            c.Reply("*1\r\n,nan\r\n", "TDIGEST.BYRANK", "teng:PRB-40:k", "0");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-40:k", "10", "20", "30", "40", "50");
            c.Reply("*6\r\n,10\r\n,20\r\n,30\r\n,50\r\n,inf\r\n,inf\r\n", "TDIGEST.BYRANK", "teng:PRB-40:k", "0", "1", "2", "4", "5", "100");
            c.Reply("-ERR T-Digest: rank needs to be non negative\r\n", "TDIGEST.BYRANK", "teng:PRB-40:k", "-1");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.BYRANK", "teng:PRB-40:missing", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-41", "TDigestByRevRankAsync", "TDIGEST.BYREVRANK returns the value at reverse ranks, -inf past the end");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-41:k");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-41:k", "10", "20", "30", "40", "50");
            c.Reply("*5\r\n,50\r\n,40\r\n,10\r\n,-inf\r\n,-inf\r\n", "TDIGEST.BYREVRANK", "teng:PRB-41:k", "0", "1", "4", "5", "100");
            c.Reply("-ERR T-Digest: error parsing rank\r\n", "TDIGEST.BYREVRANK", "teng:PRB-41:k", "x");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.BYREVRANK", "teng:PRB-41:missing", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-42", "TDigestTrimmedMeanAsync", "TDIGEST.TRIMMED_MEAN averages between two quantiles and validates them");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-42:k");
            c.Reply(",nan\r\n", "TDIGEST.TRIMMED_MEAN", "teng:PRB-42:k", "0.1", "0.9");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-42:k", "1", "2", "3", "4", "5", "6", "7", "8", "9", "100");
            c.Reply(",5.5\r\n", "TDIGEST.TRIMMED_MEAN", "teng:PRB-42:k", "0.1", "0.9");
            c.Reply(",14.5\r\n", "TDIGEST.TRIMMED_MEAN", "teng:PRB-42:k", "0", "1");
            c.Reply("-ERR T-Digest: low_cut_percentile should be lower than high_cut_percentile\r\n", "TDIGEST.TRIMMED_MEAN", "teng:PRB-42:k", "0.9", "0.1");
            c.Reply("-ERR T-Digest: low_cut_percentile and high_cut_percentile should be in [0,1]\r\n", "TDIGEST.TRIMMED_MEAN", "teng:PRB-42:k", "0", "2");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.TRIMMED_MEAN", "teng:PRB-42:missing", "0", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-PRB-43", "TDigestInfoAsync", "TDIGEST.INFO reports Redis's fields after adds and merges");
            c.Reply("+OK\r\n", "TDIGEST.CREATE", "teng:PRB-43:k", "COMPRESSION", "100");
            c.Reply("+OK\r\n", "TDIGEST.ADD", "teng:PRB-43:k", "1", "2", "3", "4", "5");
            c.Reply("%9\r\n+Compression\r\n:100\r\n+Capacity\r\n:610\r\n+Merged nodes\r\n:0\r\n+Unmerged nodes\r\n:5\r\n+Merged weight\r\n:0\r\n+Unmerged weight\r\n:5\r\n+Observations\r\n:5\r\n+Total compressions\r\n:0\r\n+Memory usage\r\n:9840\r\n", "TDIGEST.INFO", "teng:PRB-43:k");
            c.Reply("*1\r\n,3\r\n", "TDIGEST.QUANTILE", "teng:PRB-43:k", "0.5");
            c.Reply("%9\r\n+Compression\r\n:100\r\n+Capacity\r\n:610\r\n+Merged nodes\r\n:5\r\n+Unmerged nodes\r\n:0\r\n+Merged weight\r\n:5\r\n+Unmerged weight\r\n:0\r\n+Observations\r\n:5\r\n+Total compressions\r\n:1\r\n+Memory usage\r\n:9840\r\n", "TDIGEST.INFO", "teng:PRB-43:k");
            c.Reply("-ERR T-Digest: key does not exist\r\n", "TDIGEST.INFO", "teng:PRB-43:missing");
            c.Reply("+OK\r\n", "SET", "teng:PRB-43:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TDIGEST.INFO", "teng:PRB-43:s");
            cases.Add(c);
        }
    }
}
