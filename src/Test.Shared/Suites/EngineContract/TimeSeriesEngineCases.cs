namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.TimeSeries.ITimeSeriesEngine"/>, numbered T-ENG-TS-nn in
    /// interface order. Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:TS-nn:&lt;name&gt;</c>, labels <c>tengts=nn</c>), rechecked by T-ENG-000b. <c>TS.INFO</c> is a pattern
    /// because <c>memoryUsage</c> is Redis's allocator size (PepperX reports accounted bytes); the replies of the
    /// multi-series commands compare without order.
    /// </summary>
    internal static class TimeSeriesEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-TS-01", "TimeSeriesCreateAsync", "TS.CREATE makes an empty series with options and labels, refuses an existing key and bad options");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-01:s", "RETENTION", "100", "CHUNK_SIZE", "128", "DUPLICATE_POLICY", "LAST", "LABELS", "tengts", "01", "a", "b");
            c.Reply("+TSDB-TYPE\r\n", "TYPE", "teng:TS-01:s");
            c.Reply("-ERR TSDB: key already exists\r\n", "TS.CREATE", "teng:TS-01:s");
            c.Reply("-ERR TSDB: CHUNK_SIZE value must be a multiple of 8 in the range [48 .. 1048576]\r\n", "TS.CREATE", "teng:TS-01:c", "CHUNK_SIZE", "10");
            c.Reply("-ERR TSDB: Unknown DUPLICATE_POLICY\r\n", "TS.CREATE", "teng:TS-01:d", "DUPLICATE_POLICY", "bogus");
            c.Reply("-TSDB: Couldn't parse RETENTION\r\n", "TS.CREATE", "teng:TS-01:e", "RETENTION", "-1");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-01:u", "ENCODING", "UNCOMPRESSED");
            c.Reply("~1\r\n$12\r\nteng:TS-01:s\r\n", "TS.QUERYINDEX", "tengts=01");
            c.Reply("*0\r\n", "TS.GET", "teng:TS-01:s");
            c.Reply("+OK\r\n", "SET", "teng:TS-01:str", "v");
            c.Reply("-ERR TSDB: key already exists\r\n", "TS.CREATE", "teng:TS-01:str");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-02", "TimeSeriesAlterAsync", "TS.ALTER changes retention, labels, and duplicate policy; the retention then refuses old samples");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-02:s", "LABELS", "tengts", "02");
            c.Reply(":100\r\n", "TS.ADD", "teng:TS-02:s", "100", "1");
            c.Reply("+OK\r\n", "TS.ALTER", "teng:TS-02:s", "RETENTION", "50", "DUPLICATE_POLICY", "SUM", "LABELS", "tengts", "02b");
            c.Reply("~0\r\n", "TS.QUERYINDEX", "tengts=02");
            c.Reply("~1\r\n$12\r\nteng:TS-02:s\r\n", "TS.QUERYINDEX", "tengts=02b");
            c.Reply("-ERR TSDB: Timestamp is older than retention\r\n", "TS.ADD", "teng:TS-02:s", "10", "1");
            c.Reply(":100\r\n", "TS.ADD", "teng:TS-02:s", "100", "2");
            c.Reply("*2\r\n:100\r\n,3\r\n", "TS.GET", "teng:TS-02:s");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.ALTER", "teng:TS-02:missing", "RETENTION", "1");
            c.Reply("-ERR TSDB: CHUNK_SIZE value must be a multiple of 8 in the range [48 .. 1048576]\r\n", "TS.ALTER", "teng:TS-02:s", "CHUNK_SIZE", "3");
            c.Reply("+OK\r\n", "SET", "teng:TS-02:str", "v");
            c.Reply("-ERR WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TS.ALTER", "teng:TS-02:str", "RETENTION", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-03", "TimeSeriesAddAsync", "TS.ADD appends, creates the key with options, applies duplicate policies and ON_DUPLICATE, and validates");
            c.Reply(":1\r\n", "TS.ADD", "teng:TS-03:s", "1", "1", "LABELS", "tengts", "03");
            c.Reply(":2\r\n", "TS.ADD", "teng:TS-03:s", "2", "2.5");
            c.Reply("-ERR TSDB: Error at upsert, update is not supported when DUPLICATE_POLICY is set to BLOCK mode, or either current or new value is NaN and DUPLICATE_POLICY is MAX/MIN/SUM\r\n", "TS.ADD", "teng:TS-03:s", "2", "3");
            c.Reply(":2\r\n", "TS.ADD", "teng:TS-03:s", "2", "3", "ON_DUPLICATE", "SUM");
            c.Reply(":1\r\n", "TS.ADD", "teng:TS-03:s", "1", "0", "ON_DUPLICATE", "MIN");
            c.Reply("*2\r\n*2\r\n:1\r\n,0\r\n*2\r\n:2\r\n,5.5\r\n", "TS.RANGE", "teng:TS-03:s", "-", "+");
            c.Reply("-ERR TSDB: invalid timestamp\r\n", "TS.ADD", "teng:TS-03:s", "abc", "1");
            c.Reply("-ERR TSDB: invalid value\r\n", "TS.ADD", "teng:TS-03:s", "3", "abc");
            c.Reply("-ERR TSDB: invalid timestamp, must be a nonnegative integer\r\n", "TS.ADD", "teng:TS-03:s", "-5", "1");
            c.Reply(":1000\r\n", "TS.ADD", "teng:TS-03:r", "1000", "1", "RETENTION", "10");
            c.Reply("-ERR TSDB: Timestamp is older than retention\r\n", "TS.ADD", "teng:TS-03:r", "5", "1");
            c.Reply("+OK\r\n", "SET", "teng:TS-03:str", "v");
            c.Reply("-ERR TSDB: the key is not a TSDB key\r\n", "TS.ADD", "teng:TS-03:str", "1", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-04", "TimeSeriesMAddAsync", "TS.MADD writes several series and replies per sample, errors in place");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-04:a");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-04:b");
            c.Reply("*3\r\n:1\r\n:1\r\n:2\r\n", "TS.MADD", "teng:TS-04:a", "1", "1", "teng:TS-04:b", "1", "2", "teng:TS-04:a", "2", "3");
            c.Reply("*2\r\n-ERR TSDB: Error at upsert, update is not supported when DUPLICATE_POLICY is set to BLOCK mode, or either current or new value is NaN and DUPLICATE_POLICY is MAX/MIN/SUM\r\n-ERR TSDB: the key is not a TSDB key\r\n", "TS.MADD", "teng:TS-04:a", "1", "9", "teng:TS-04:missing", "1", "1");
            c.Reply("*2\r\n*2\r\n:1\r\n,1\r\n*2\r\n:2\r\n,3\r\n", "TS.RANGE", "teng:TS-04:a", "-", "+");
            c.Reply("-ERR wrong number of arguments for 'ts.madd' command\r\n", "TS.MADD", "teng:TS-04:a", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:TS-04:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-05", "TimeSeriesIncrByAsync", "TS.INCRBY and TS.DECRBY add to the last value, create the key, and refuse older timestamps");
            c.Reply(":10\r\n", "TS.INCRBY", "teng:TS-05:s", "5", "TIMESTAMP", "10");
            c.Reply(":10\r\n", "TS.INCRBY", "teng:TS-05:s", "2", "TIMESTAMP", "10");
            c.Reply(":20\r\n", "TS.DECRBY", "teng:TS-05:s", "1.5", "TIMESTAMP", "20");
            c.Reply("*2\r\n:20\r\n,5.5\r\n", "TS.GET", "teng:TS-05:s");
            c.Reply("-TSDB: timestamp must be equal to or higher than the maximum existing timestamp\r\n", "TS.INCRBY", "teng:TS-05:s", "1", "TIMESTAMP", "5");
            c.Reply("*2\r\n*2\r\n:10\r\n,7\r\n*2\r\n:20\r\n,5.5\r\n", "TS.RANGE", "teng:TS-05:s", "-", "+");
            c.Reply("-ERR TSDB: invalid increase/decrease value\r\n", "TS.INCRBY", "teng:TS-05:s", "x");
            c.Reply("+OK\r\n", "SET", "teng:TS-05:str", "v");
            c.Reply("-ERR WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TS.INCRBY", "teng:TS-05:str", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-06", "TimeSeriesDeleteAsync", "TS.DEL removes an inclusive range and returns the count");
            c.Reply("*4\r\n-ERR TSDB: the key is not a TSDB key\r\n-ERR TSDB: the key is not a TSDB key\r\n-ERR TSDB: the key is not a TSDB key\r\n-ERR TSDB: the key is not a TSDB key\r\n", "TS.MADD", "teng:TS-06:s", "1", "1", "teng:TS-06:s", "2", "2", "teng:TS-06:s", "3", "3", "teng:TS-06:s", "4", "4");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-06:s");
            c.Reply("*4\r\n:1\r\n:2\r\n:3\r\n:4\r\n", "TS.MADD", "teng:TS-06:s", "1", "1", "teng:TS-06:s", "2", "2", "teng:TS-06:s", "3", "3", "teng:TS-06:s", "4", "4");
            c.Reply(":2\r\n", "TS.DEL", "teng:TS-06:s", "2", "3");
            c.Reply(":0\r\n", "TS.DEL", "teng:TS-06:s", "10", "20");
            c.Reply("*2\r\n*2\r\n:1\r\n,1\r\n*2\r\n:4\r\n,4\r\n", "TS.RANGE", "teng:TS-06:s", "-", "+");
            c.Reply(":2\r\n", "TS.DEL", "teng:TS-06:s", "0", "100");
            c.Reply(":1\r\n", "EXISTS", "teng:TS-06:s");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.DEL", "teng:TS-06:missing", "0", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-07", "TimeSeriesGetAsync", "TS.GET returns the last sample, an empty array for an empty series, and errors for a missing key");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-07:s");
            c.Reply("*0\r\n", "TS.GET", "teng:TS-07:s");
            c.Reply(":5\r\n", "TS.ADD", "teng:TS-07:s", "5", "1.25");
            c.Reply(":7\r\n", "TS.ADD", "teng:TS-07:s", "7", "-3");
            c.Reply("*2\r\n:7\r\n,-3\r\n", "TS.GET", "teng:TS-07:s");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.GET", "teng:TS-07:missing");
            c.Reply("+OK\r\n", "SET", "teng:TS-07:str", "v");
            c.Reply("-ERR WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "TS.GET", "teng:TS-07:str");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-08", "TimeSeriesInfoAsync", "TS.INFO reports totals, timestamps, options, labels, and rules (memory usage as a pattern)");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-08:s", "RETENTION", "1000", "LABELS", "tengts", "08", "kind", "x");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-08:d");
            c.Reply("+OK\r\n", "TS.CREATERULE", "teng:TS-08:s", "teng:TS-08:d", "AGGREGATION", "max", "100");
            c.Reply(":10\r\n", "TS.ADD", "teng:TS-08:s", "10", "1");
            c.Reply(":20\r\n", "TS.ADD", "teng:TS-08:s", "20", "2");
            c.Pattern("%14\r\n\\+totalSamples\r\n:2\r\n\\+memoryUsage\r\n:[0-9]+\r\n\\+firstTimestamp\r\n:10\r\n\\+lastTimestamp\r\n:20\r\n\\+retentionTime\r\n:1000\r\n\\+chunkCount\r\n:1\r\n\\+chunkSize\r\n:4096\r\n\\+chunkType\r\n\\+compressed\r\n\\+duplicatePolicy\r\n\\+block\r\n\\+labels\r\n%2\r\n\\$6\r\ntengts\r\n\\$2\r\n08\r\n\\$4\r\nkind\r\n\\$1\r\nx\r\n\\+sourceKey\r\n_\r\n\\+rules\r\n%1\r\n\\$12\r\nteng:TS-08:d\r\n\\*3\r\n:100\r\n\\+MAX\r\n:0\r\n\\+ignoreMaxTimeDiff\r\n:0\r\n\\+ignoreMaxValDiff\r\n,0\r\n", "TS.INFO", "teng:TS-08:s");
            c.Pattern("%14\r\n\\+totalSamples\r\n:0\r\n\\+memoryUsage\r\n:[0-9]+\r\n\\+firstTimestamp\r\n:0\r\n\\+lastTimestamp\r\n:0\r\n\\+retentionTime\r\n:0\r\n\\+chunkCount\r\n:1\r\n\\+chunkSize\r\n:4096\r\n\\+chunkType\r\n\\+compressed\r\n\\+duplicatePolicy\r\n\\+block\r\n\\+labels\r\n%0\r\n\\+sourceKey\r\n\\$12\r\nteng:TS-08:s\r\n\\+rules\r\n%0\r\n\\+ignoreMaxTimeDiff\r\n:0\r\n\\+ignoreMaxValDiff\r\n,0\r\n", "TS.INFO", "teng:TS-08:d");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.INFO", "teng:TS-08:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-09", "TimeSeriesRangeAsync", "TS.RANGE and TS.REVRANGE filter, count, aggregate with alignment, empty buckets, and bucket timestamps");
            c.Reply("*1\r\n-ERR TSDB: the key is not a TSDB key\r\n", "TS.MADD", "teng:TS-09:x", "1", "1");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-09:s");
            c.Reply("*5\r\n:1\r\n:5\r\n:12\r\n:33\r\n:34\r\n", "TS.MADD", "teng:TS-09:s", "1", "1", "teng:TS-09:s", "5", "5", "teng:TS-09:s", "12", "2", "teng:TS-09:s", "33", "8", "teng:TS-09:s", "34", "4");
            c.Reply("*5\r\n*2\r\n:1\r\n,1\r\n*2\r\n:5\r\n,5\r\n*2\r\n:12\r\n,2\r\n*2\r\n:33\r\n,8\r\n*2\r\n:34\r\n,4\r\n", "TS.RANGE", "teng:TS-09:s", "-", "+");
            c.Reply("*2\r\n*2\r\n:34\r\n,4\r\n*2\r\n:33\r\n,8\r\n", "TS.REVRANGE", "teng:TS-09:s", "-", "+", "COUNT", "2");
            c.Reply("*2\r\n*2\r\n:5\r\n,5\r\n*2\r\n:33\r\n,8\r\n", "TS.RANGE", "teng:TS-09:s", "2", "33", "FILTER_BY_TS", "5", "33", "34", "FILTER_BY_VALUE", "2", "8");
            c.Reply("*3\r\n*2\r\n:0\r\n,3\r\n*2\r\n:10\r\n,2\r\n*2\r\n:30\r\n,6\r\n", "TS.RANGE", "teng:TS-09:s", "-", "+", "AGGREGATION", "avg", "10");
            c.Reply("*5\r\n*2\r\n:0\r\n,1\r\n*2\r\n:3\r\n,7\r\n*2\r\n:13\r\n,0\r\n*2\r\n:23\r\n,0\r\n*2\r\n:33\r\n,12\r\n", "TS.RANGE", "teng:TS-09:s", "-", "+", "ALIGN", "3", "AGGREGATION", "sum", "10", "EMPTY");
            c.Reply("*3\r\n*2\r\n:10\r\n,5\r\n*2\r\n:20\r\n,2\r\n*2\r\n:40\r\n,8\r\n", "TS.RANGE", "teng:TS-09:s", "-", "+", "AGGREGATION", "max", "10", "BUCKETTIMESTAMP", "end");
            c.Reply("*3\r\n*2\r\n:30\r\n,2\r\n*2\r\n:10\r\n,1\r\n*2\r\n:0\r\n,2\r\n", "TS.REVRANGE", "teng:TS-09:s", "-", "+", "AGGREGATION", "count", "10");
            c.Reply("-ERR TSDB: Unknown aggregation type\r\n", "TS.RANGE", "teng:TS-09:s", "-", "+", "AGGREGATION", "bogus", "10");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.RANGE", "teng:TS-09:missing", "-", "+");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-10", "TimeSeriesMultiRangeAsync", "TS.MRANGE and TS.MREVRANGE read every matching series with labels, aggregation, and GROUPBY REDUCE");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-10:a", "LABELS", "tengts", "10", "kind", "cpu");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-10:b", "LABELS", "tengts", "10", "kind", "mem");
            c.Reply("*4\r\n:1\r\n:11\r\n:1\r\n:11\r\n", "TS.MADD", "teng:TS-10:a", "1", "1", "teng:TS-10:a", "11", "2", "teng:TS-10:b", "1", "10", "teng:TS-10:b", "11", "20");
            c.Unordered("%2\r\n$12\r\nteng:TS-10:a\r\n*3\r\n%0\r\n%1\r\n$11\r\naggregators\r\n*0\r\n*2\r\n*2\r\n:1\r\n,1\r\n*2\r\n:11\r\n,2\r\n$12\r\nteng:TS-10:b\r\n*3\r\n%0\r\n%1\r\n$11\r\naggregators\r\n*0\r\n*2\r\n*2\r\n:1\r\n,10\r\n*2\r\n:11\r\n,20\r\n", "TS.MRANGE", "-", "+", "FILTER", "tengts=10");
            c.Unordered("%1\r\n$12\r\nteng:TS-10:a\r\n*3\r\n%2\r\n$6\r\ntengts\r\n$2\r\n10\r\n$4\r\nkind\r\n$3\r\ncpu\r\n%1\r\n$11\r\naggregators\r\n*0\r\n*2\r\n*2\r\n:1\r\n,1\r\n*2\r\n:11\r\n,2\r\n", "TS.MRANGE", "-", "+", "WITHLABELS", "FILTER", "tengts=10", "kind=cpu");
            c.Unordered("%2\r\n$12\r\nteng:TS-10:a\r\n*3\r\n%0\r\n%1\r\n$11\r\naggregators\r\n*0\r\n*1\r\n*2\r\n:11\r\n,2\r\n$12\r\nteng:TS-10:b\r\n*3\r\n%0\r\n%1\r\n$11\r\naggregators\r\n*0\r\n*1\r\n*2\r\n:11\r\n,20\r\n", "TS.MREVRANGE", "-", "+", "COUNT", "1", "FILTER", "tengts=10");
            c.Unordered("%2\r\n$12\r\nteng:TS-10:a\r\n*3\r\n%0\r\n%1\r\n$11\r\naggregators\r\n*1\r\n$3\r\nsum\r\n*2\r\n*2\r\n:0\r\n,1\r\n*2\r\n:10\r\n,2\r\n$12\r\nteng:TS-10:b\r\n*3\r\n%0\r\n%1\r\n$11\r\naggregators\r\n*1\r\n$3\r\nsum\r\n*2\r\n*2\r\n:0\r\n,10\r\n*2\r\n:10\r\n,20\r\n", "TS.MRANGE", "-", "+", "AGGREGATION", "sum", "10", "FILTER", "tengts=10");
            c.Reply("%1\r\n$9\r\ntengts=10\r\n*4\r\n%0\r\n%1\r\n$8\r\nreducers\r\n*1\r\n$3\r\nsum\r\n%1\r\n$7\r\nsources\r\n*2\r\n$12\r\nteng:TS-10:a\r\n$12\r\nteng:TS-10:b\r\n*2\r\n*2\r\n:1\r\n,11\r\n*2\r\n:11\r\n,22\r\n", "TS.MRANGE", "-", "+", "FILTER", "tengts=10", "GROUPBY", "tengts", "REDUCE", "sum");
            c.Reply("-ERR TSDB: please provide at least one matcher\r\n", "TS.MRANGE", "-", "+", "FILTER", "kind!=cpu");
            c.Reply("%0\r\n", "TS.MRANGE", "-", "+", "FILTER", "tengts=nothing10");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-11", "TimeSeriesMGetAsync", "TS.MGET reads the last sample of every matching series");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-11:a", "LABELS", "tengts", "11", "kind", "cpu");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-11:b", "LABELS", "tengts", "11", "kind", "mem");
            c.Reply(":5\r\n", "TS.ADD", "teng:TS-11:a", "5", "1");
            c.Unordered("%2\r\n$12\r\nteng:TS-11:a\r\n*2\r\n%0\r\n*2\r\n:5\r\n,1\r\n$12\r\nteng:TS-11:b\r\n*2\r\n%0\r\n*0\r\n", "TS.MGET", "FILTER", "tengts=11");
            c.Unordered("%2\r\n$12\r\nteng:TS-11:a\r\n*2\r\n%2\r\n$6\r\ntengts\r\n$2\r\n11\r\n$4\r\nkind\r\n$3\r\ncpu\r\n*2\r\n:5\r\n,1\r\n$12\r\nteng:TS-11:b\r\n*2\r\n%2\r\n$6\r\ntengts\r\n$2\r\n11\r\n$4\r\nkind\r\n$3\r\nmem\r\n*0\r\n", "TS.MGET", "WITHLABELS", "FILTER", "tengts=11");
            c.Unordered("%2\r\n$12\r\nteng:TS-11:a\r\n*2\r\n%1\r\n$4\r\nkind\r\n$3\r\ncpu\r\n*2\r\n:5\r\n,1\r\n$12\r\nteng:TS-11:b\r\n*2\r\n%1\r\n$4\r\nkind\r\n$3\r\nmem\r\n*0\r\n", "TS.MGET", "SELECTED_LABELS", "kind", "FILTER", "tengts=11", "kind=(cpu,mem)");
            c.Reply("%0\r\n", "TS.MGET", "FILTER", "tengts=nothing11");
            c.Reply("-ERR TSDB: please provide at least one matcher\r\n", "TS.MGET", "FILTER", "kind!=cpu");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-12", "TimeSeriesQueryIndexAsync", "TS.QUERYINDEX lists the keys of series matching every filter");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-12:a", "LABELS", "tengts", "12", "kind", "cpu");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-12:b", "LABELS", "tengts", "12", "kind", "mem");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-12:c", "LABELS", "tengts", "12");
            c.Unordered("~3\r\n$12\r\nteng:TS-12:a\r\n$12\r\nteng:TS-12:b\r\n$12\r\nteng:TS-12:c\r\n", "TS.QUERYINDEX", "tengts=12");
            c.Unordered("~1\r\n$12\r\nteng:TS-12:c\r\n", "TS.QUERYINDEX", "tengts=12", "kind=");
            c.Unordered("~2\r\n$12\r\nteng:TS-12:a\r\n$12\r\nteng:TS-12:b\r\n", "TS.QUERYINDEX", "tengts=12", "kind!=");
            c.Unordered("~2\r\n$12\r\nteng:TS-12:b\r\n$12\r\nteng:TS-12:c\r\n", "TS.QUERYINDEX", "tengts=12", "kind!=cpu");
            c.Unordered("~2\r\n$12\r\nteng:TS-12:a\r\n$12\r\nteng:TS-12:b\r\n", "TS.QUERYINDEX", "tengts=12", "kind=(cpu,mem)");
            c.Reply(":1\r\n", "DEL", "teng:TS-12:a");
            c.Unordered("~2\r\n$12\r\nteng:TS-12:b\r\n$12\r\nteng:TS-12:c\r\n", "TS.QUERYINDEX", "tengts=12");
            c.Reply("-ERR TSDB: please provide at least one matcher\r\n", "TS.QUERYINDEX", "kind!=cpu");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-13", "TimeSeriesQueryLabelsAsync", "TS.QUERYLABELS lists label names and the values of a label over matching series");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-13:a", "LABELS", "tengts", "13", "kind", "cpu");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-13:b", "LABELS", "tengts", "13", "kind", "mem", "zone", "z1");
            c.Unordered("~3\r\n$4\r\nkind\r\n$6\r\ntengts\r\n$4\r\nzone\r\n", "TS.QUERYLABELS", "LABELS", "FILTER", "tengts=13");
            c.Unordered("~2\r\n$3\r\ncpu\r\n$3\r\nmem\r\n", "TS.QUERYLABELS", "VALUES", "kind", "FILTER", "tengts=13");
            c.Unordered("~1\r\n$2\r\nz1\r\n", "TS.QUERYLABELS", "VALUES", "zone", "FILTER", "tengts=13", "kind=mem");
            c.Reply("~0\r\n", "TS.QUERYLABELS", "VALUES", "none", "FILTER", "tengts=13");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-14", "TimeSeriesNRangeAsync", "TS.NRANGE and TS.NREVRANGE read named series");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-14:a");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-14:b");
            c.Reply("*3\r\n:1\r\n:11\r\n:1\r\n", "TS.MADD", "teng:TS-14:a", "1", "1", "teng:TS-14:a", "11", "2", "teng:TS-14:b", "1", "10");
            c.Reply("*2\r\n*2\r\n:1\r\n*2\r\n,1\r\n,10\r\n*2\r\n:11\r\n*2\r\n,2\r\n,nan\r\n", "TS.NRANGE", "2", "teng:TS-14:a", "teng:TS-14:b", "-", "+");
            c.Reply("*1\r\n*2\r\n:11\r\n*2\r\n,2\r\n,nan\r\n", "TS.NREVRANGE", "2", "teng:TS-14:a", "teng:TS-14:b", "-", "+", "COUNT", "1");
            c.Reply("*2\r\n*2\r\n:0\r\n*2\r\n,1\r\n,10\r\n*2\r\n:10\r\n*2\r\n,2\r\n,nan\r\n", "TS.NRANGE", "2", "teng:TS-14:a", "teng:TS-14:b", "-", "+", "AGGREGATION", "sum", "max", "10");
            c.Reply("-ERR TSDB: the number of AGGREGATION arguments must be equal to numkeys\r\n", "TS.NRANGE", "2", "teng:TS-14:a", "teng:TS-14:b", "-", "+", "AGGREGATION", "sum", "10");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.NRANGE", "2", "teng:TS-14:a", "teng:TS-14:missing", "-", "+");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-15", "TimeSeriesReadAsync", "TS.READ reads samples after a cursor (non-blocking)");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-15:s");
            c.Reply("*3\r\n:1\r\n:2\r\n:3\r\n", "TS.MADD", "teng:TS-15:s", "1", "1", "teng:TS-15:s", "2", "2", "teng:TS-15:s", "3", "3");
            c.Reply("*3\r\n*2\r\n:1\r\n,1\r\n*2\r\n:2\r\n,2\r\n*2\r\n:3\r\n,3\r\n", "TS.READ", "teng:TS-15:s", "-");
            c.Reply("*3\r\n*2\r\n:1\r\n,1\r\n*2\r\n:2\r\n,2\r\n*2\r\n:3\r\n,3\r\n", "TS.READ", "teng:TS-15:s", "1");
            c.Reply("*1\r\n*2\r\n:1\r\n,1\r\n", "TS.READ", "teng:TS-15:s", "1", "MAX_COUNT", "1");
            c.Reply("*1\r\n*2\r\n:3\r\n,3\r\n", "TS.READ", "teng:TS-15:s", "+");
            c.Reply("*0\r\n", "TS.READ", "teng:TS-15:s", "$");
            c.Reply("*0\r\n", "TS.READ", "teng:TS-15:missing", "-");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-16", "TimeSeriesCreateRuleAsync", "TS.CREATERULE links a source to a destination, refuses chains, self rules, duplicates, and missing keys");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-16:s");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-16:d");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-16:e");
            c.Reply("+OK\r\n", "TS.CREATERULE", "teng:TS-16:s", "teng:TS-16:d", "AGGREGATION", "sum", "10");
            c.Reply("-ERR TSDB: the destination key already has a src rule\r\n", "TS.CREATERULE", "teng:TS-16:s", "teng:TS-16:d", "AGGREGATION", "sum", "10");
            c.Reply("-ERR TSDB: the source key already has a source rule\r\n", "TS.CREATERULE", "teng:TS-16:d", "teng:TS-16:e", "AGGREGATION", "sum", "10");
            c.Reply("-ERR TSDB: the source key and destination key should be different\r\n", "TS.CREATERULE", "teng:TS-16:s", "teng:TS-16:s", "AGGREGATION", "sum", "10");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.CREATERULE", "teng:TS-16:s", "teng:TS-16:missing", "AGGREGATION", "sum", "10");
            c.Reply("-ERR TSDB: Unknown aggregation type\r\n", "TS.CREATERULE", "teng:TS-16:s", "teng:TS-16:e", "AGGREGATION", "bogus", "10");
            c.Reply("-ERR TSDB: bucketDuration must be greater than zero\r\n", "TS.CREATERULE", "teng:TS-16:s", "teng:TS-16:e", "AGGREGATION", "avg", "0");
            c.Reply("+OK\r\n", "TS.CREATERULE", "teng:TS-16:s", "teng:TS-16:e", "AGGREGATION", "avg", "10", "5");
            cases.Add(c);

            c = new EngineCase("T-ENG-TS-17", "TimeSeriesDeleteRuleAsync", "TS.DELETERULE removes a rule and refuses a missing one");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-17:s");
            c.Reply("+OK\r\n", "TS.CREATE", "teng:TS-17:d");
            c.Reply("+OK\r\n", "TS.CREATERULE", "teng:TS-17:s", "teng:TS-17:d", "AGGREGATION", "sum", "10");
            c.Reply("+OK\r\n", "TS.DELETERULE", "teng:TS-17:s", "teng:TS-17:d");
            c.Reply("-ERR TSDB: compaction rule does not exist\r\n", "TS.DELETERULE", "teng:TS-17:s", "teng:TS-17:d");
            c.Reply("-ERR TSDB: the key does not exist\r\n", "TS.DELETERULE", "teng:TS-17:missing", "teng:TS-17:d");
            c.Reply("+OK\r\n", "TS.CREATERULE", "teng:TS-17:d", "teng:TS-17:s", "AGGREGATION", "sum", "10");
            cases.Add(c);
        }
    }
}
