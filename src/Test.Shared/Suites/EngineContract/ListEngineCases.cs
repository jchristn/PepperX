namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Lists.IListEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class ListEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-062", "ListPushAsync", "LPUSH, RPUSH, LPUSHX, and RPUSHX add in argument order and return the length");
            c.Reply(":2\r\n", "RPUSH", "teng:062:l", "a", "b");
            c.Reply(":4\r\n", "LPUSH", "teng:062:l", "c", "d");
            c.Reply("*4\r\n$1\r\nd\r\n$1\r\nc\r\n$1\r\na\r\n$1\r\nb\r\n", "LRANGE", "teng:062:l", "0", "-1");
            c.Reply(":5\r\n", "RPUSHX", "teng:062:l", "e");
            c.Reply(":6\r\n", "LPUSHX", "teng:062:l", "f");
            c.Reply(":0\r\n", "LPUSHX", "teng:062:missing", "a");
            c.Reply(":0\r\n", "RPUSHX", "teng:062:missing", "a");
            c.Reply(":0\r\n", "EXISTS", "teng:062:missing");
            c.Reply("*6\r\n$1\r\nf\r\n$1\r\nd\r\n$1\r\nc\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\ne\r\n", "LRANGE", "teng:062:l", "0", "-1");
            c.Reply("+OK\r\n", "SET", "teng:062:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LPUSH", "teng:062:s", "a");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "RPUSHX", "teng:062:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-063", "ListPopAsync", "LPOP and RPOP pop one or a count, return an empty array for count 0, nil when missing, and delete an emptied list");
            c.Reply(":5\r\n", "RPUSH", "teng:063:l", "a", "b", "c", "d", "e");
            c.Reply("$1\r\na\r\n", "LPOP", "teng:063:l");
            c.Reply("$1\r\ne\r\n", "RPOP", "teng:063:l");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "LPOP", "teng:063:l", "2");
            c.Reply("*0\r\n", "RPOP", "teng:063:l", "0");
            c.Reply("*1\r\n$1\r\nd\r\n", "RPOP", "teng:063:l", "5");
            c.Reply(":0\r\n", "EXISTS", "teng:063:l");
            c.Reply("_\r\n", "LPOP", "teng:063:l");
            c.Reply("_\r\n", "LPOP", "teng:063:l", "2");
            c.Reply("_\r\n", "RPOP", "teng:063:l", "0");
            c.Reply("-ERR value is out of range, must be positive\r\n", "LPOP", "teng:063:l", "-1");
            c.Reply("-ERR value is out of range, must be positive\r\n", "LPOP", "teng:063:l", "x");
            c.Reply("+OK\r\n", "SET", "teng:063:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LPOP", "teng:063:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-064", "ListMultiPopAsync", "LMPOP, BLPOP, BRPOP, and BLMPOP pop from the first non-empty list when data is available");
            c.Reply(":3\r\n", "RPUSH", "teng:064:b", "1", "2", "3");
            c.Reply("*2\r\n$10\r\nteng:064:b\r\n*1\r\n$1\r\n1\r\n", "LMPOP", "2", "teng:064:a", "teng:064:b", "LEFT");
            c.Reply("*2\r\n$10\r\nteng:064:b\r\n*2\r\n$1\r\n3\r\n$1\r\n2\r\n", "LMPOP", "2", "teng:064:a", "teng:064:b", "RIGHT", "COUNT", "5");
            c.Reply(":0\r\n", "EXISTS", "teng:064:b");
            c.Reply("_\r\n", "LMPOP", "1", "teng:064:a", "LEFT");
            c.Reply("-ERR numkeys should be greater than 0\r\n", "LMPOP", "0", "teng:064:a", "LEFT");
            c.Reply("-ERR syntax error\r\n", "LMPOP", "2", "teng:064:a", "LEFT");
            c.Reply("-ERR count should be greater than 0\r\n", "LMPOP", "1", "teng:064:a", "LEFT", "COUNT", "0");
            c.Reply(":1\r\n", "RPUSH", "teng:064:c", "x");
            c.Reply("*2\r\n$10\r\nteng:064:c\r\n$1\r\nx\r\n", "BLPOP", "teng:064:a", "teng:064:c", "0");
            c.Reply(":2\r\n", "RPUSH", "teng:064:c", "y", "z");
            c.Reply("*2\r\n$10\r\nteng:064:c\r\n$1\r\nz\r\n", "BRPOP", "teng:064:c", "1");
            c.Reply("*2\r\n$10\r\nteng:064:c\r\n*1\r\n$1\r\ny\r\n", "BLMPOP", "1", "1", "teng:064:c", "LEFT", "COUNT", "2");
            c.Reply("-ERR timeout is negative\r\n", "BLPOP", "teng:064:c", "-1");
            c.Reply("+OK\r\n", "SET", "teng:064:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LMPOP", "1", "teng:064:s", "LEFT");
            cases.Add(c);

            c = new EngineCase("T-ENG-065", "ListLengthAsync", "LLEN counts elements, 0 when missing");
            c.Reply(":3\r\n", "RPUSH", "teng:065:l", "a", "b", "c");
            c.Reply(":3\r\n", "LLEN", "teng:065:l");
            c.Reply(":0\r\n", "LLEN", "teng:065:missing");
            c.Reply("+OK\r\n", "SET", "teng:065:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LLEN", "teng:065:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-066", "ListRangeAsync", "LRANGE clamps and counts from the end");
            c.Reply(":4\r\n", "RPUSH", "teng:066:l", "a", "b", "c", "d");
            c.Reply("*4\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n$1\r\nd\r\n", "LRANGE", "teng:066:l", "0", "-1");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "LRANGE", "teng:066:l", "1", "2");
            c.Reply("*2\r\n$1\r\nc\r\n$1\r\nd\r\n", "LRANGE", "teng:066:l", "-2", "-1");
            c.Reply("*0\r\n", "LRANGE", "teng:066:l", "5", "10");
            c.Reply("*0\r\n", "LRANGE", "teng:066:l", "2", "1");
            c.Reply("*4\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n$1\r\nd\r\n", "LRANGE", "teng:066:l", "-100", "100");
            c.Reply("*0\r\n", "LRANGE", "teng:066:missing", "0", "-1");
            c.Reply("-ERR value is not an integer or out of range\r\n", "LRANGE", "teng:066:l", "a", "b");
            c.Reply("+OK\r\n", "SET", "teng:066:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LRANGE", "teng:066:s", "0", "-1");
            cases.Add(c);

            c = new EngineCase("T-ENG-067", "ListIndexAsync", "LINDEX reads from either end, nil out of range");
            c.Reply(":3\r\n", "RPUSH", "teng:067:l", "a", "b", "c");
            c.Reply("$1\r\na\r\n", "LINDEX", "teng:067:l", "0");
            c.Reply("$1\r\nc\r\n", "LINDEX", "teng:067:l", "-1");
            c.Reply("_\r\n", "LINDEX", "teng:067:l", "10");
            c.Reply("_\r\n", "LINDEX", "teng:067:l", "-10");
            c.Reply("_\r\n", "LINDEX", "teng:067:missing", "0");
            c.Reply("-ERR value is not an integer or out of range\r\n", "LINDEX", "teng:067:l", "x");
            c.Reply("+OK\r\n", "SET", "teng:067:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LINDEX", "teng:067:s", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-068", "ListSetAsync", "LSET replaces by index and refuses a missing key or an index out of range");
            c.Reply(":3\r\n", "RPUSH", "teng:068:l", "a", "b", "c");
            c.Reply("+OK\r\n", "LSET", "teng:068:l", "1", "x");
            c.Reply("+OK\r\n", "LSET", "teng:068:l", "-1", "y");
            c.Reply("*3\r\n$1\r\na\r\n$1\r\nx\r\n$1\r\ny\r\n", "LRANGE", "teng:068:l", "0", "-1");
            c.Reply("-ERR index out of range\r\n", "LSET", "teng:068:l", "5", "z");
            c.Reply("-ERR no such key\r\n", "LSET", "teng:068:missing", "0", "a");
            c.Reply("+OK\r\n", "SET", "teng:068:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LSET", "teng:068:s", "0", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-069", "ListInsertAsync", "LINSERT inserts around the first pivot, -1 without it, 0 for a missing key");
            c.Reply(":3\r\n", "RPUSH", "teng:069:l", "a", "c", "a");
            c.Reply(":4\r\n", "LINSERT", "teng:069:l", "BEFORE", "c", "b");
            c.Reply(":5\r\n", "LINSERT", "teng:069:l", "AFTER", "a", "d");
            c.Reply(":-1\r\n", "LINSERT", "teng:069:l", "BEFORE", "z", "x");
            c.Reply(":0\r\n", "LINSERT", "teng:069:missing", "BEFORE", "a", "b");
            c.Reply("*5\r\n$1\r\na\r\n$1\r\nd\r\n$1\r\nb\r\n$1\r\nc\r\n$1\r\na\r\n", "LRANGE", "teng:069:l", "0", "-1");
            c.Reply("-ERR syntax error\r\n", "LINSERT", "teng:069:l", "MIDDLE", "a", "b");
            c.Reply("+OK\r\n", "SET", "teng:069:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LINSERT", "teng:069:s", "BEFORE", "a", "b");
            cases.Add(c);

            c = new EngineCase("T-ENG-070", "ListRemoveAsync", "LREM removes from the head, the tail, or everywhere, and deletes an emptied list");
            c.Reply(":5\r\n", "RPUSH", "teng:070:l", "a", "b", "a", "c", "a");
            c.Reply(":2\r\n", "LREM", "teng:070:l", "2", "a");
            c.Reply("*3\r\n$1\r\nb\r\n$1\r\nc\r\n$1\r\na\r\n", "LRANGE", "teng:070:l", "0", "-1");
            c.Reply(":4\r\n", "RPUSH", "teng:070:l", "b");
            c.Reply(":1\r\n", "LREM", "teng:070:l", "-1", "b");
            c.Reply("*3\r\n$1\r\nb\r\n$1\r\nc\r\n$1\r\na\r\n", "LRANGE", "teng:070:l", "0", "-1");
            c.Reply(":1\r\n", "LREM", "teng:070:l", "0", "b");
            c.Reply(":0\r\n", "LREM", "teng:070:missing", "0", "a");
            c.Reply(":1\r\n", "LREM", "teng:070:l", "0", "c");
            c.Reply(":1\r\n", "LREM", "teng:070:l", "0", "a");
            c.Reply(":0\r\n", "EXISTS", "teng:070:l");
            c.Reply("+OK\r\n", "SET", "teng:070:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LREM", "teng:070:s", "0", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-071", "ListTrimAsync", "LTRIM keeps a range and deletes the key when it is empty");
            c.Reply(":5\r\n", "RPUSH", "teng:071:l", "a", "b", "c", "d", "e");
            c.Reply("+OK\r\n", "LTRIM", "teng:071:l", "1", "3");
            c.Reply("*3\r\n$1\r\nb\r\n$1\r\nc\r\n$1\r\nd\r\n", "LRANGE", "teng:071:l", "0", "-1");
            c.Reply("+OK\r\n", "LTRIM", "teng:071:l", "-2", "-1");
            c.Reply("*2\r\n$1\r\nc\r\n$1\r\nd\r\n", "LRANGE", "teng:071:l", "0", "-1");
            c.Reply("+OK\r\n", "LTRIM", "teng:071:l", "5", "10");
            c.Reply(":0\r\n", "EXISTS", "teng:071:l");
            c.Reply("+OK\r\n", "LTRIM", "teng:071:missing", "0", "1");
            c.Reply("+OK\r\n", "SET", "teng:071:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LTRIM", "teng:071:s", "0", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-072", "ListPositionAsync", "LPOS honours RANK, COUNT, and MAXLEN and validates them");
            c.Reply(":8\r\n", "RPUSH", "teng:072:l", "a", "b", "c", "1", "2", "3", "c", "c");
            c.Reply(":2\r\n", "LPOS", "teng:072:l", "c");
            c.Reply(":6\r\n", "LPOS", "teng:072:l", "c", "RANK", "2");
            c.Reply(":7\r\n", "LPOS", "teng:072:l", "c", "RANK", "-1");
            c.Reply("*3\r\n:2\r\n:6\r\n:7\r\n", "LPOS", "teng:072:l", "c", "COUNT", "0");
            c.Reply("*2\r\n:7\r\n:6\r\n", "LPOS", "teng:072:l", "c", "COUNT", "2", "RANK", "-1");
            c.Reply("_\r\n", "LPOS", "teng:072:l", "c", "MAXLEN", "2");
            c.Reply("*2\r\n:2\r\n:6\r\n", "LPOS", "teng:072:l", "c", "COUNT", "0", "MAXLEN", "7");
            c.Reply("_\r\n", "LPOS", "teng:072:l", "z");
            c.Reply("*0\r\n", "LPOS", "teng:072:l", "z", "COUNT", "2");
            c.Reply("_\r\n", "LPOS", "teng:072:missing", "a");
            c.Reply("*0\r\n", "LPOS", "teng:072:missing", "a", "COUNT", "1");
            c.Reply("-ERR RANK can't be zero: use 1 to start from the first match, 2 from the second ... or use negative to start from the end of the list\r\n", "LPOS", "teng:072:l", "c", "RANK", "0");
            c.Reply("-ERR value is out of range, value must between -9223372036854775807 and 9223372036854775807\r\n", "LPOS", "teng:072:l", "c", "RANK", "-9223372036854775808");
            c.Reply("-ERR COUNT can't be negative\r\n", "LPOS", "teng:072:l", "c", "COUNT", "-1");
            c.Reply("-ERR MAXLEN can't be negative\r\n", "LPOS", "teng:072:l", "c", "MAXLEN", "-1");
            c.Reply("+OK\r\n", "SET", "teng:072:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LPOS", "teng:072:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-073", "ListMoveAsync", "LMOVE, RPOPLPUSH, BLMOVE, and BRPOPLPUSH move one element, rotate onto the same list, and check types first");
            c.Reply(":3\r\n", "RPUSH", "teng:073:a", "1", "2", "3");
            c.Reply("$1\r\n3\r\n", "LMOVE", "teng:073:a", "teng:073:b", "RIGHT", "LEFT");
            c.Reply("$1\r\n1\r\n", "LMOVE", "teng:073:a", "teng:073:b", "LEFT", "RIGHT");
            c.Reply("*1\r\n$1\r\n2\r\n", "LRANGE", "teng:073:a", "0", "-1");
            c.Reply("*2\r\n$1\r\n3\r\n$1\r\n1\r\n", "LRANGE", "teng:073:b", "0", "-1");
            c.Reply(":2\r\n", "RPUSH", "teng:073:a", "4");
            c.Reply("$1\r\n4\r\n", "RPOPLPUSH", "teng:073:a", "teng:073:a");
            c.Reply("*2\r\n$1\r\n4\r\n$1\r\n2\r\n", "LRANGE", "teng:073:a", "0", "-1");
            c.Reply("_\r\n", "LMOVE", "teng:073:missing", "teng:073:b", "LEFT", "LEFT");
            c.Reply("+OK\r\n", "SET", "teng:073:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LMOVE", "teng:073:b", "teng:073:s", "LEFT", "LEFT");
            c.Reply("*2\r\n$1\r\n3\r\n$1\r\n1\r\n", "LRANGE", "teng:073:b", "0", "-1");
            c.Reply("$1\r\n3\r\n", "BLMOVE", "teng:073:b", "teng:073:c", "LEFT", "LEFT", "0");
            c.Reply("$1\r\n1\r\n", "BRPOPLPUSH", "teng:073:b", "teng:073:c", "0");
            c.Reply(":0\r\n", "EXISTS", "teng:073:b");
            c.Reply("*2\r\n$1\r\n1\r\n$1\r\n3\r\n", "LRANGE", "teng:073:c", "0", "-1");
            c.Reply("-ERR syntax error\r\n", "LMOVE", "teng:073:a", "teng:073:b", "UP", "LEFT");
            cases.Add(c);

            c = new EngineCase("T-ENG-074", "ListMoveManyAsync", "LMOVEM moves one or a count of elements one by one or in bulk and deletes an emptied source");
            c.Reply(":6\r\n", "RPUSH", "teng:074:la", "1", "2", "3", "4", "5", "6");
            c.Reply("*1\r\n$1\r\n1\r\n", "LMOVEM", "teng:074:la", "teng:074:lb", "LEFT", "RIGHT");
            c.Reply("*2\r\n$1\r\n5\r\n$1\r\n6\r\n", "LMOVEM", "teng:074:la", "teng:074:lb", "RIGHT", "LEFT", "COUNT", "2", "BULK");
            c.Reply("*3\r\n$1\r\n5\r\n$1\r\n6\r\n$1\r\n1\r\n", "LRANGE", "teng:074:lb", "0", "-1");
            c.Reply("*2\r\n$1\r\n3\r\n$1\r\n4\r\n", "LMOVEM", "teng:074:la", "teng:074:lb", "RIGHT", "LEFT", "COUNT", "2", "OBO");
            c.Reply("*5\r\n$1\r\n3\r\n$1\r\n4\r\n$1\r\n5\r\n$1\r\n6\r\n$1\r\n1\r\n", "LRANGE", "teng:074:lb", "0", "-1");
            c.Reply("_\r\n", "LMOVEM", "teng:074:la", "teng:074:lb", "LEFT", "LEFT", "EXACTLY", "5", "OBO");
            c.Reply("*1\r\n$1\r\n2\r\n", "LRANGE", "teng:074:la", "0", "-1");
            c.Reply("*1\r\n$1\r\n2\r\n", "LMOVEM", "teng:074:la", "teng:074:lb", "LEFT", "LEFT", "EXACTLY", "1", "BULK");
            c.Reply(":0\r\n", "EXISTS", "teng:074:la");
            c.Reply("_\r\n", "LMOVEM", "teng:074:la", "teng:074:lb", "LEFT", "LEFT");
            c.Reply("*2\r\n$1\r\n2\r\n$1\r\n3\r\n", "LMOVEM", "teng:074:lb", "teng:074:lb", "LEFT", "RIGHT", "COUNT", "2", "BULK");
            c.Reply("*6\r\n$1\r\n4\r\n$1\r\n5\r\n$1\r\n6\r\n$1\r\n1\r\n$1\r\n2\r\n$1\r\n3\r\n", "LRANGE", "teng:074:lb", "0", "-1");
            c.Reply("-ERR count should be greater than 0\r\n", "LMOVEM", "teng:074:lb", "teng:074:lc", "LEFT", "LEFT", "COUNT", "0", "OBO");
            c.Reply("-ERR count should be greater than 0\r\n", "LMOVEM", "teng:074:lb", "teng:074:lc", "LEFT", "LEFT", "COUNT", "-1", "OBO");
            c.Reply("-ERR syntax error\r\n", "LMOVEM", "teng:074:lb", "teng:074:lc", "LEFT", "LEFT", "COUNT", "2");
            c.Reply("+OK\r\n", "SET", "teng:074:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "LMOVEM", "teng:074:lb", "teng:074:s", "LEFT", "LEFT");
            c.Reply("*6\r\n$1\r\n4\r\n$1\r\n5\r\n$1\r\n6\r\n$1\r\n1\r\n$1\r\n2\r\n$1\r\n3\r\n", "LRANGE", "teng:074:lb", "0", "-1");
            cases.Add(c);
        }
    }
}
