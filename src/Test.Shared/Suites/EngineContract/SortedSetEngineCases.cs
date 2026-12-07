namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.SortedSets.ISortedSetEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class SortedSetEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-087", "SortedSetAddAsync", "ZADD applies NX, XX, GT, LT, CH, and INCR, and validates scores and option combinations");
            c.Reply(":2\r\n", "ZADD", "teng:087:z", "1", "a", "2", "b");
            c.Reply(":1\r\n", "ZADD", "teng:087:z", "NX", "5", "a", "3", "c");
            c.Reply(":0\r\n", "ZADD", "teng:087:z", "XX", "5", "a", "4", "d");
            c.Reply(":1\r\n", "ZADD", "teng:087:z", "XX", "CH", "6", "a");
            c.Reply(":0\r\n", "ZADD", "teng:087:z", "GT", "1", "a");
            c.Reply(":1\r\n", "ZADD", "teng:087:z", "GT", "CH", "7", "a");
            c.Reply(":0\r\n", "ZADD", "teng:087:z", "LT", "CH", "8", "a");
            c.Reply(",4\r\n", "ZADD", "teng:087:z", "INCR", "2", "b");
            c.Reply("_\r\n", "ZADD", "teng:087:z", "NX", "INCR", "1", "b");
            c.Reply(":2\r\n", "ZADD", "teng:087:z", "1.5", "f", "-2", "g");
            c.Reply("*5\r\n*2\r\n$1\r\ng\r\n,-2\r\n*2\r\n$1\r\nf\r\n,1.5\r\n*2\r\n$1\r\nc\r\n,3\r\n*2\r\n$1\r\nb\r\n,4\r\n*2\r\n$1\r\na\r\n,7\r\n", "ZRANGE", "teng:087:z", "0", "-1", "WITHSCORES");
            c.Reply(":1\r\n", "ZADD", "teng:087:z", "+inf", "e");
            c.Reply("-ERR resulting score is not a number (NaN)\r\n", "ZADD", "teng:087:z", "INCR", "-inf", "e");
            c.Reply("-ERR XX and NX options at the same time are not compatible\r\n", "ZADD", "teng:087:z", "NX", "XX", "1", "a");
            c.Reply("-ERR GT, LT, and/or NX options at the same time are not compatible\r\n", "ZADD", "teng:087:z", "GT", "LT", "1", "a");
            c.Reply("-ERR GT, LT, and/or NX options at the same time are not compatible\r\n", "ZADD", "teng:087:z", "NX", "GT", "1", "a");
            c.Reply("-ERR INCR option supports a single increment-element pair\r\n", "ZADD", "teng:087:z", "INCR", "1", "a", "2", "b");
            c.Reply("-ERR value is not a valid float\r\n", "ZADD", "teng:087:z", "nan", "a");
            c.Reply("-ERR wrong number of arguments for 'zadd' command\r\n", "ZADD", "teng:087:z", "1");
            c.Reply("-ERR value is not a valid float\r\n", "ZADD", "teng:087:z", "x", "a");
            c.Reply("+OK\r\n", "SET", "teng:087:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZADD", "teng:087:s", "1", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-088", "SortedSetRemoveAsync", "ZREM counts removed members and deletes an emptied set");
            c.Reply(":2\r\n", "ZADD", "teng:088:z", "1", "a", "2", "b");
            c.Reply(":1\r\n", "ZREM", "teng:088:z", "a", "z", "a");
            c.Reply(":1\r\n", "ZREM", "teng:088:z", "b");
            c.Reply(":0\r\n", "EXISTS", "teng:088:z");
            c.Reply(":0\r\n", "ZREM", "teng:088:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:088:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZREM", "teng:088:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-089", "SortedSetCardinalityAsync", "ZCARD counts members, 0 when missing");
            c.Reply(":2\r\n", "ZADD", "teng:089:z", "1", "a", "2", "b");
            c.Reply(":2\r\n", "ZCARD", "teng:089:z");
            c.Reply(":0\r\n", "ZCARD", "teng:089:missing");
            c.Reply("+OK\r\n", "SET", "teng:089:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZCARD", "teng:089:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-090", "SortedSetScoreAsync", "ZSCORE and ZMSCORE return doubles with nil for missing members");
            c.Reply(":3\r\n", "ZADD", "teng:090:z", "1.5", "a", "2", "b", "-inf", "c");
            c.Reply(",1.5\r\n", "ZSCORE", "teng:090:z", "a");
            c.Reply(",-inf\r\n", "ZSCORE", "teng:090:z", "c");
            c.Reply("_\r\n", "ZSCORE", "teng:090:z", "z");
            c.Reply("_\r\n", "ZSCORE", "teng:090:missing", "a");
            c.Reply("*3\r\n,1.5\r\n_\r\n,2\r\n", "ZMSCORE", "teng:090:z", "a", "z", "b");
            c.Reply("*1\r\n_\r\n", "ZMSCORE", "teng:090:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:090:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZSCORE", "teng:090:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-091", "SortedSetRankAsync", "ZRANK and ZREVRANK give ranks, with WITHSCORE, nil for missing members");
            c.Reply(":3\r\n", "ZADD", "teng:091:z", "1", "a", "2", "b", "3", "c");
            c.Reply(":2\r\n", "ZRANK", "teng:091:z", "c");
            c.Reply(":0\r\n", "ZREVRANK", "teng:091:z", "c");
            c.Reply("_\r\n", "ZRANK", "teng:091:z", "z");
            c.Reply("*2\r\n:2\r\n,3\r\n", "ZRANK", "teng:091:z", "c", "WITHSCORE");
            c.Reply("*2\r\n:2\r\n,1\r\n", "ZREVRANK", "teng:091:z", "a", "WITHSCORE");
            c.Reply("_\r\n", "ZRANK", "teng:091:z", "z", "WITHSCORE");
            c.Reply("_\r\n", "ZRANK", "teng:091:missing", "a");
            c.Reply("-ERR syntax error\r\n", "ZRANK", "teng:091:z", "a", "BAD");
            c.Reply("+OK\r\n", "SET", "teng:091:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZRANK", "teng:091:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-092", "SortedSetCountAsync", "ZCOUNT counts inclusive and exclusive score ranges and validates bounds");
            c.Reply(":3\r\n", "ZADD", "teng:092:z", "1", "a", "2", "b", "3", "c");
            c.Reply(":3\r\n", "ZCOUNT", "teng:092:z", "-inf", "+inf");
            c.Reply(":2\r\n", "ZCOUNT", "teng:092:z", "(1", "3");
            c.Reply(":1\r\n", "ZCOUNT", "teng:092:z", "2", "(3");
            c.Reply(":0\r\n", "ZCOUNT", "teng:092:z", "3", "1");
            c.Reply(":0\r\n", "ZCOUNT", "teng:092:missing", "0", "1");
            c.Reply("-ERR min or max is not a float\r\n", "ZCOUNT", "teng:092:z", "x", "1");
            c.Reply(":1\r\n", "ZCOUNT", "teng:092:z", "(", "1");
            c.Reply("+OK\r\n", "SET", "teng:092:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZCOUNT", "teng:092:s", "0", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-093", "SortedSetLexCountAsync", "ZLEXCOUNT counts lex ranges and validates bounds");
            c.Reply(":4\r\n", "ZADD", "teng:093:z", "0", "a", "0", "b", "0", "c", "0", "d");
            c.Reply(":4\r\n", "ZLEXCOUNT", "teng:093:z", "-", "+");
            c.Reply(":2\r\n", "ZLEXCOUNT", "teng:093:z", "[b", "[c");
            c.Reply(":2\r\n", "ZLEXCOUNT", "teng:093:z", "(a", "(d");
            c.Reply(":0\r\n", "ZLEXCOUNT", "teng:093:z", "+", "-");
            c.Reply(":0\r\n", "ZLEXCOUNT", "teng:093:missing", "-", "+");
            c.Reply("-ERR min or max not valid string range item\r\n", "ZLEXCOUNT", "teng:093:z", "a", "b");
            c.Reply("+OK\r\n", "SET", "teng:093:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZLEXCOUNT", "teng:093:s", "-", "+");
            cases.Add(c);

            c = new EngineCase("T-ENG-094", "SortedSetRangeAsync", "ZRANGE by rank, score, and lex with REV, LIMIT, and WITHSCORES, and the legacy range commands");
            c.Reply(":4\r\n", "ZADD", "teng:094:z", "1", "a", "2", "b", "3", "c", "4", "d");
            c.Reply(":4\r\n", "ZADD", "teng:094:lx", "0", "a", "0", "b", "0", "c", "0", "d");
            c.Reply("*4\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n$1\r\nd\r\n", "ZRANGE", "teng:094:z", "0", "-1");
            c.Reply("*2\r\n*2\r\n$1\r\nb\r\n,2\r\n*2\r\n$1\r\nc\r\n,3\r\n", "ZRANGE", "teng:094:z", "1", "2", "WITHSCORES");
            c.Reply("*4\r\n$1\r\nd\r\n$1\r\nc\r\n$1\r\nb\r\n$1\r\na\r\n", "ZRANGE", "teng:094:z", "0", "-1", "REV");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "ZRANGE", "teng:094:z", "(1", "3", "BYSCORE");
            c.Reply("*2\r\n$1\r\nc\r\n$1\r\nb\r\n", "ZRANGE", "teng:094:z", "3", "1", "BYSCORE", "REV", "LIMIT", "0", "2");
            c.Reply("*3\r\n*2\r\n$1\r\nb\r\n,2\r\n*2\r\n$1\r\nc\r\n,3\r\n*2\r\n$1\r\nd\r\n,4\r\n", "ZRANGE", "teng:094:z", "-inf", "+inf", "BYSCORE", "LIMIT", "1", "-1", "WITHSCORES");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "ZRANGE", "teng:094:lx", "[b", "(d", "BYLEX");
            c.Reply("*2\r\n$1\r\nc\r\n$1\r\nb\r\n", "ZRANGE", "teng:094:lx", "+", "-", "BYLEX", "REV", "LIMIT", "1", "2");
            c.Reply("*2\r\n*2\r\n$1\r\nb\r\n,2\r\n*2\r\n$1\r\nc\r\n,3\r\n", "ZRANGEBYSCORE", "teng:094:z", "-inf", "+inf", "WITHSCORES", "LIMIT", "1", "2");
            c.Reply("*3\r\n$1\r\nd\r\n$1\r\nc\r\n$1\r\nb\r\n", "ZREVRANGEBYSCORE", "teng:094:z", "+inf", "2");
            c.Reply("*2\r\n$1\r\na\r\n$1\r\nb\r\n", "ZRANGEBYLEX", "teng:094:lx", "-", "[b");
            c.Reply("*2\r\n$1\r\nd\r\n$1\r\nc\r\n", "ZREVRANGEBYLEX", "teng:094:lx", "+", "(b");
            c.Reply("*2\r\n*2\r\n$1\r\nd\r\n,4\r\n*2\r\n$1\r\nc\r\n,3\r\n", "ZREVRANGE", "teng:094:z", "0", "1", "WITHSCORES");
            c.Reply("*0\r\n", "ZRANGE", "teng:094:z", "5", "10");
            c.Reply("*0\r\n", "ZRANGE", "teng:094:missing", "0", "-1");
            c.Reply("-ERR syntax error, LIMIT is only supported in combination with either BYSCORE or BYLEX\r\n", "ZRANGE", "teng:094:z", "0", "-1", "LIMIT", "0", "1");
            c.Reply("-ERR min or max not valid string range item\r\n", "ZRANGE", "teng:094:lx", "a", "b", "BYLEX");
            c.Reply("-ERR syntax error, WITHSCORES not supported in combination with BYLEX\r\n", "ZRANGE", "teng:094:z", "0", "-1", "BYLEX", "WITHSCORES");
            c.Reply("+OK\r\n", "SET", "teng:094:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZRANGE", "teng:094:s", "0", "-1");
            cases.Add(c);

            c = new EngineCase("T-ENG-095", "SortedSetRangeStoreAsync", "ZRANGESTORE stores a range and deletes the destination for an empty one");
            c.Reply(":3\r\n", "ZADD", "teng:095:z", "1", "a", "2", "b", "3", "c");
            c.Reply(":3\r\n", "ZADD", "teng:095:lx", "0", "a", "0", "b", "0", "c");
            c.Reply(":2\r\n", "ZRANGESTORE", "teng:095:d", "teng:095:z", "1", "2");
            c.Reply("*2\r\n*2\r\n$1\r\nb\r\n,2\r\n*2\r\n$1\r\nc\r\n,3\r\n", "ZRANGE", "teng:095:d", "0", "-1", "WITHSCORES");
            c.Reply(":0\r\n", "ZRANGESTORE", "teng:095:d", "teng:095:z", "10", "20");
            c.Reply(":0\r\n", "EXISTS", "teng:095:d");
            c.Reply(":2\r\n", "ZRANGESTORE", "teng:095:d", "teng:095:lx", "[b", "+", "BYLEX");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "ZRANGE", "teng:095:d", "0", "-1");
            c.Reply(":2\r\n", "ZRANGESTORE", "teng:095:d", "teng:095:z", "2", "1", "BYSCORE", "REV");
            c.Reply("*2\r\n*2\r\n$1\r\na\r\n,1\r\n*2\r\n$1\r\nb\r\n,2\r\n", "ZRANGE", "teng:095:d", "0", "-1", "WITHSCORES");
            c.Reply(":0\r\n", "ZRANGESTORE", "teng:095:d", "teng:095:missing", "0", "-1");
            c.Reply(":0\r\n", "EXISTS", "teng:095:d");
            c.Reply("+OK\r\n", "SET", "teng:095:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZRANGESTORE", "teng:095:d", "teng:095:s", "0", "-1");
            cases.Add(c);

            c = new EngineCase("T-ENG-096", "SortedSetRemoveRangeAsync", "ZREMRANGEBYRANK, ZREMRANGEBYSCORE, and ZREMRANGEBYLEX remove ranges and delete an emptied set");
            c.Reply(":4\r\n", "ZADD", "teng:096:z", "1", "a", "2", "b", "3", "c", "4", "d");
            c.Reply(":3\r\n", "ZADD", "teng:096:lx", "0", "a", "0", "b", "0", "c");
            c.Reply(":1\r\n", "ZREMRANGEBYRANK", "teng:096:z", "0", "0");
            c.Reply(":1\r\n", "ZREMRANGEBYSCORE", "teng:096:z", "(2", "3");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nd\r\n", "ZRANGE", "teng:096:z", "0", "-1");
            c.Reply(":2\r\n", "ZREMRANGEBYLEX", "teng:096:lx", "[a", "[b");
            c.Reply("*1\r\n$1\r\nc\r\n", "ZRANGE", "teng:096:lx", "0", "-1");
            c.Reply(":2\r\n", "ZREMRANGEBYRANK", "teng:096:z", "0", "-1");
            c.Reply(":0\r\n", "EXISTS", "teng:096:z");
            c.Reply(":0\r\n", "ZREMRANGEBYRANK", "teng:096:missing", "0", "-1");
            c.Reply("-ERR min or max is not a float\r\n", "ZREMRANGEBYSCORE", "teng:096:lx", "x", "1");
            c.Reply("+OK\r\n", "SET", "teng:096:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZREMRANGEBYRANK", "teng:096:s", "0", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-097", "SortedSetPopAsync", "ZPOPMIN and ZPOPMAX pop one or a count and delete an emptied set");
            c.Reply(":3\r\n", "ZADD", "teng:097:z", "1", "a", "2", "b", "3", "c");
            c.Reply("*2\r\n$1\r\na\r\n,1\r\n", "ZPOPMIN", "teng:097:z");
            c.Reply("*2\r\n*2\r\n$1\r\nc\r\n,3\r\n*2\r\n$1\r\nb\r\n,2\r\n", "ZPOPMAX", "teng:097:z", "2");
            c.Reply(":0\r\n", "EXISTS", "teng:097:z");
            c.Reply("*0\r\n", "ZPOPMIN", "teng:097:z");
            c.Reply("*0\r\n", "ZPOPMIN", "teng:097:z", "0");
            c.Reply(":1\r\n", "ZADD", "teng:097:y", "1", "a");
            c.Reply("*0\r\n", "ZPOPMAX", "teng:097:y", "0");
            c.Reply("*1\r\n*2\r\n$1\r\na\r\n,1\r\n", "ZPOPMIN", "teng:097:y", "1");
            c.Reply("-ERR value is out of range, must be positive\r\n", "ZPOPMIN", "teng:097:y", "-1");
            c.Reply("+OK\r\n", "SET", "teng:097:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZPOPMIN", "teng:097:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-098", "SortedSetMultiPopAsync", "ZMPOP, BZPOPMIN, BZPOPMAX, and BZMPOP pop from the first non-empty set when data is available");
            c.Reply(":3\r\n", "ZADD", "teng:098:b", "1", "x", "2", "y", "3", "z");
            c.Reply("*2\r\n$10\r\nteng:098:b\r\n*1\r\n*2\r\n$1\r\nx\r\n,1\r\n", "ZMPOP", "2", "teng:098:a", "teng:098:b", "MIN");
            c.Reply("*2\r\n$10\r\nteng:098:b\r\n*2\r\n*2\r\n$1\r\nz\r\n,3\r\n*2\r\n$1\r\ny\r\n,2\r\n", "ZMPOP", "2", "teng:098:a", "teng:098:b", "MAX", "COUNT", "5");
            c.Reply(":0\r\n", "EXISTS", "teng:098:b");
            c.Reply("_\r\n", "ZMPOP", "1", "teng:098:a", "MIN");
            c.Reply("-ERR numkeys should be greater than 0\r\n", "ZMPOP", "0", "teng:098:a", "MIN");
            c.Reply("-ERR count should be greater than 0\r\n", "ZMPOP", "1", "teng:098:a", "MIN", "COUNT", "0");
            c.Reply(":1\r\n", "ZADD", "teng:098:c", "5", "q");
            c.Reply("*3\r\n$10\r\nteng:098:c\r\n$1\r\nq\r\n,5\r\n", "BZPOPMIN", "teng:098:a", "teng:098:c", "0");
            c.Reply(":3\r\n", "ZADD", "teng:098:c", "6", "r", "7", "s", "8", "t");
            c.Reply("*3\r\n$10\r\nteng:098:c\r\n$1\r\nt\r\n,8\r\n", "BZPOPMAX", "teng:098:c", "1");
            c.Reply("*2\r\n$10\r\nteng:098:c\r\n*1\r\n*2\r\n$1\r\nr\r\n,6\r\n", "BZMPOP", "0", "1", "teng:098:c", "MIN", "COUNT", "1");
            c.Reply("-ERR timeout is negative\r\n", "BZPOPMIN", "teng:098:c", "-1");
            c.Reply("+OK\r\n", "SET", "teng:098:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZMPOP", "1", "teng:098:s", "MIN");
            cases.Add(c);

            c = new EngineCase("T-ENG-099", "SortedSetRandomMemberAsync", "ZRANDMEMBER follows Redis's count rules with WITHSCORES");
            c.Reply(":1\r\n", "ZADD", "teng:099:z", "1", "a");
            c.Reply("$1\r\na\r\n", "ZRANDMEMBER", "teng:099:z");
            c.Reply("*2\r\n*2\r\n$1\r\na\r\n,1\r\n*2\r\n$1\r\na\r\n,1\r\n", "ZRANDMEMBER", "teng:099:z", "-2", "WITHSCORES");
            c.Reply("*1\r\n$1\r\na\r\n", "ZRANDMEMBER", "teng:099:z", "1");
            c.Reply(":1\r\n", "ZADD", "teng:099:z", "2", "b");
            c.Unordered("*2\r\n*2\r\n$1\r\nb\r\n,2\r\n*2\r\n$1\r\na\r\n,1\r\n", "ZRANDMEMBER", "teng:099:z", "5", "WITHSCORES");
            c.Unordered("*2\r\n$1\r\nb\r\n$1\r\na\r\n", "ZRANDMEMBER", "teng:099:z", "5");
            c.Reply("*0\r\n", "ZRANDMEMBER", "teng:099:z", "0");
            c.Reply("_\r\n", "ZRANDMEMBER", "teng:099:missing");
            c.Reply("*0\r\n", "ZRANDMEMBER", "teng:099:missing", "2");
            c.Reply("-ERR syntax error\r\n", "ZRANDMEMBER", "teng:099:z", "1", "BAD");
            c.Reply("+OK\r\n", "SET", "teng:099:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZRANDMEMBER", "teng:099:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-100", "SortedSetCombineAsync", "ZUNION, ZINTER, and ZDIFF apply WEIGHTS and AGGREGATE, read plain sets as score 1, and validate numkeys");
            c.Reply(":2\r\n", "ZADD", "teng:100:a", "1", "x", "2", "y");
            c.Reply(":2\r\n", "ZADD", "teng:100:b", "10", "y", "20", "z");
            c.Reply(":2\r\n", "SADD", "teng:100:s", "y", "w");
            c.Reply("*3\r\n*2\r\n$1\r\nx\r\n,1\r\n*2\r\n$1\r\ny\r\n,12\r\n*2\r\n$1\r\nz\r\n,20\r\n", "ZUNION", "2", "teng:100:a", "teng:100:b", "WITHSCORES");
            c.Reply("*3\r\n*2\r\n$1\r\nx\r\n,2\r\n*2\r\n$1\r\ny\r\n,10\r\n*2\r\n$1\r\nz\r\n,20\r\n", "ZUNION", "2", "teng:100:a", "teng:100:b", "WEIGHTS", "2", "1", "AGGREGATE", "MAX", "WITHSCORES");
            c.Reply("*1\r\n*2\r\n$1\r\ny\r\n,12\r\n", "ZINTER", "2", "teng:100:a", "teng:100:b", "WITHSCORES");
            c.Reply("*1\r\n$1\r\ny\r\n", "ZINTER", "2", "teng:100:a", "teng:100:b", "AGGREGATE", "MIN");
            c.Reply("*1\r\n*2\r\n$1\r\nx\r\n,1\r\n", "ZDIFF", "2", "teng:100:a", "teng:100:b", "WITHSCORES");
            c.Reply("*3\r\n*2\r\n$1\r\nw\r\n,1\r\n*2\r\n$1\r\nx\r\n,1\r\n*2\r\n$1\r\ny\r\n,3\r\n", "ZUNION", "2", "teng:100:a", "teng:100:s", "WITHSCORES");
            c.Reply("*0\r\n", "ZINTER", "2", "teng:100:a", "teng:100:missing");
            c.Reply("*0\r\n", "ZUNION", "1", "teng:100:missing");
            c.Reply("-ERR at least 1 input key is needed for 'zinter' command\r\n", "ZINTER", "0", "teng:100:a");
            c.Reply("-ERR syntax error\r\n", "ZUNION", "3", "teng:100:a", "teng:100:b");
            c.Reply("-ERR syntax error\r\n", "ZUNION", "2", "teng:100:a", "teng:100:b", "WEIGHTS", "1");
            c.Reply("-ERR syntax error\r\n", "ZUNION", "2", "teng:100:a", "teng:100:b", "AGGREGATE", "AVG");
            c.Reply("+OK\r\n", "SET", "teng:100:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZUNION", "1", "teng:100:str");
            cases.Add(c);

            c = new EngineCase("T-ENG-101", "SortedSetCombineStoreAsync", "ZUNIONSTORE, ZINTERSTORE, and ZDIFFSTORE store the result and delete the destination when it is empty");
            c.Reply(":2\r\n", "ZADD", "teng:101:a", "1", "x", "2", "y");
            c.Reply(":2\r\n", "ZADD", "teng:101:b", "10", "y", "20", "z");
            c.Reply(":3\r\n", "ZUNIONSTORE", "teng:101:d", "2", "teng:101:a", "teng:101:b");
            c.Reply("*3\r\n*2\r\n$1\r\nx\r\n,1\r\n*2\r\n$1\r\ny\r\n,12\r\n*2\r\n$1\r\nz\r\n,20\r\n", "ZRANGE", "teng:101:d", "0", "-1", "WITHSCORES");
            c.Reply(":1\r\n", "ZINTERSTORE", "teng:101:d", "2", "teng:101:a", "teng:101:b", "WEIGHTS", "1", "0.5");
            c.Reply("*1\r\n*2\r\n$1\r\ny\r\n,7\r\n", "ZRANGE", "teng:101:d", "0", "-1", "WITHSCORES");
            c.Reply(":1\r\n", "ZDIFFSTORE", "teng:101:d", "2", "teng:101:b", "teng:101:a");
            c.Reply("*1\r\n*2\r\n$1\r\nz\r\n,20\r\n", "ZRANGE", "teng:101:d", "0", "-1", "WITHSCORES");
            c.Reply(":0\r\n", "ZINTERSTORE", "teng:101:d", "2", "teng:101:a", "teng:101:missing");
            c.Reply(":0\r\n", "EXISTS", "teng:101:d");
            c.Reply("-ERR at least 1 input key is needed for 'zunionstore' command\r\n", "ZUNIONSTORE", "teng:101:d", "0", "teng:101:a");
            c.Reply("+OK\r\n", "SET", "teng:101:str", "v");
            c.Reply(":2\r\n", "ZUNIONSTORE", "teng:101:str", "1", "teng:101:a");
            c.Reply("+zset\r\n", "TYPE", "teng:101:str");
            cases.Add(c);

            c = new EngineCase("T-ENG-102", "SortedSetIntersectCardinalityAsync", "ZINTERCARD counts the intersection, capped by LIMIT");
            c.Reply(":3\r\n", "ZADD", "teng:102:a", "1", "x", "2", "y", "3", "z");
            c.Reply(":2\r\n", "ZADD", "teng:102:b", "1", "y", "2", "z");
            c.Reply(":2\r\n", "ZINTERCARD", "2", "teng:102:a", "teng:102:b");
            c.Reply(":1\r\n", "ZINTERCARD", "2", "teng:102:a", "teng:102:b", "LIMIT", "1");
            c.Reply(":2\r\n", "ZINTERCARD", "2", "teng:102:a", "teng:102:b", "LIMIT", "0");
            c.Reply(":0\r\n", "ZINTERCARD", "1", "teng:102:missing");
            c.Reply("-ERR at least 1 input key is needed for 'zintercard' command\r\n", "ZINTERCARD", "0", "teng:102:a");
            c.Reply("-ERR LIMIT can't be negative\r\n", "ZINTERCARD", "2", "teng:102:a", "teng:102:b", "LIMIT", "-1");
            c.Reply("+OK\r\n", "SET", "teng:102:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZINTERCARD", "1", "teng:102:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-103", "SortedSetScanAsync", "ZSCAN returns members and scores of a small set in one page, with MATCH, and rejects NOSCORES and a bad cursor");
            c.Reply(":3\r\n", "ZADD", "teng:103:z", "1", "a", "2.5", "b", "3", "c");
            c.Unordered("*2\r\n$1\r\n0\r\n*6\r\n$1\r\na\r\n$1\r\n1\r\n$1\r\nb\r\n$3\r\n2.5\r\n$1\r\nc\r\n$1\r\n3\r\n", "ZSCAN", "teng:103:z", "0", "COUNT", "1000");
            c.Unordered("*2\r\n$1\r\n0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "ZSCAN", "teng:103:z", "0", "MATCH", "a*", "COUNT", "1000");
            c.Unordered("-ERR syntax error\r\n", "ZSCAN", "teng:103:z", "0", "COUNT", "1000", "NOSCORES");
            c.Reply("*2\r\n$1\r\n0\r\n*0\r\n", "ZSCAN", "teng:103:missing", "0");
            c.Reply("-ERR invalid cursor\r\n", "ZSCAN", "teng:103:z", "x");
            c.Reply("+OK\r\n", "SET", "teng:103:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZSCAN", "teng:103:s", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-104", "SortedSetMoveAsync", "ZMOVE moves the lowest, highest, or a score range of members with their scores and deletes an emptied source");
            c.Reply(":4\r\n", "ZADD", "teng:104:za", "1", "a", "2", "b", "3", "c", "4", "d");
            c.Reply("*1\r\n*2\r\n$1\r\na\r\n,1\r\n", "ZMOVE", "teng:104:za", "teng:104:zb", "MIN");
            c.Reply("*2\r\n*2\r\n$1\r\nd\r\n,4\r\n*2\r\n$1\r\nc\r\n,3\r\n", "ZMOVE", "teng:104:za", "teng:104:zb", "MAX", "COUNT", "2");
            c.Reply("*3\r\n*2\r\n$1\r\na\r\n,1\r\n*2\r\n$1\r\nc\r\n,3\r\n*2\r\n$1\r\nd\r\n,4\r\n", "ZRANGE", "teng:104:zb", "0", "-1", "WITHSCORES");
            c.Reply("_\r\n", "ZMOVE", "teng:104:za", "teng:104:zb", "BYSCORE", "0", "1");
            c.Reply("*1\r\n*2\r\n$1\r\nb\r\n,2\r\n", "ZMOVE", "teng:104:za", "teng:104:zb", "BYSCORE", "0", "10");
            c.Reply(":0\r\n", "EXISTS", "teng:104:za");
            c.Reply("_\r\n", "ZMOVE", "teng:104:missing", "teng:104:zb", "MIN");
            c.Reply(":1\r\n", "ZADD", "teng:104:za", "9", "q");
            c.Reply("-ERR count should be greater than 0\r\n", "ZMOVE", "teng:104:za", "teng:104:zb", "MIN", "COUNT", "0");
            c.Reply("-ERR min or max is not a float\r\n", "ZMOVE", "teng:104:za", "teng:104:zb", "BYSCORE", "x", "1");
            c.Reply("+OK\r\n", "SET", "teng:104:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZMOVE", "teng:104:za", "teng:104:s", "MIN");
            c.Reply(":1\r\n", "ZCARD", "teng:104:za");
            cases.Add(c);

            c = new EngineCase("T-ENG-105", "SortedSetMoveMembersAsync", "ZMOVEMEMBER moves named members with NX and XX conditions and deletes an emptied source");
            c.Reply(":3\r\n", "ZADD", "teng:105:za", "5", "e", "6", "f", "7", "a");
            c.Reply(":1\r\n", "ZADD", "teng:105:zb", "1", "a");
            c.Reply("*1\r\n*2\r\n$1\r\ne\r\n,5\r\n", "ZMOVEMEMBER", "teng:105:za", "teng:105:zb", "MEMBERS", "2", "e", "zz");
            c.Reply("_\r\n", "ZMOVEMEMBER", "teng:105:za", "teng:105:zb", "NX", "MEMBERS", "1", "a");
            c.Reply("*1\r\n*2\r\n$1\r\nf\r\n,6\r\n", "ZMOVEMEMBER", "teng:105:za", "teng:105:zb", "NX", "MEMBERS", "1", "f");
            c.Reply("*1\r\n*2\r\n$1\r\na\r\n,7\r\n", "ZMOVEMEMBER", "teng:105:za", "teng:105:zb", "XX", "MEMBERS", "1", "a");
            c.Reply("*3\r\n*2\r\n$1\r\ne\r\n,5\r\n*2\r\n$1\r\nf\r\n,6\r\n*2\r\n$1\r\na\r\n,7\r\n", "ZRANGE", "teng:105:zb", "0", "-1", "WITHSCORES");
            c.Reply(":0\r\n", "EXISTS", "teng:105:za");
            c.Reply("_\r\n", "ZMOVEMEMBER", "teng:105:missing", "teng:105:zb", "MEMBERS", "1", "a");
            c.Reply("-ERR The `num-members` parameter must match the number of arguments\r\n", "ZMOVEMEMBER", "teng:105:zb", "teng:105:zc", "MEMBERS", "2", "a");
            c.Reply("+OK\r\n", "SET", "teng:105:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "ZMOVEMEMBER", "teng:105:zb", "teng:105:s", "MEMBERS", "1", "a");
            cases.Add(c);
        }
    }
}
