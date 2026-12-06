namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Hashes.IHashEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class HashEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-045", "HashSetAsync", "HSET counts new fields, HMSET replies OK, HSETNX sets only a new field");
            c.Reply(":2\r\n", "HSET", "teng:045:h", "a", "1", "b", "2");
            c.Reply(":1\r\n", "HSET", "teng:045:h", "a", "9", "c", "3");
            c.Unordered("%3\r\n$1\r\na\r\n$1\r\n9\r\n$1\r\nb\r\n$1\r\n2\r\n$1\r\nc\r\n$1\r\n3\r\n", "HGETALL", "teng:045:h");
            c.Reply("+OK\r\n", "HMSET", "teng:045:h", "d", "4");
            c.Reply(":0\r\n", "HSETNX", "teng:045:h", "a", "x");
            c.Reply(":1\r\n", "HSETNX", "teng:045:h", "e", "5");
            c.Reply("$1\r\n9\r\n", "HGET", "teng:045:h", "a");
            c.Reply(":5\r\n", "HLEN", "teng:045:h");
            c.Reply("-ERR wrong number of arguments for 'hset' command\r\n", "HSET", "teng:045:h", "a");
            c.Reply("-ERR wrong number of arguments for 'hset' command\r\n", "HSET", "teng:045:h", "a", "1", "b");
            c.Reply("+OK\r\n", "SET", "teng:045:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HSET", "teng:045:s", "a", "1");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HSETNX", "teng:045:s", "a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-046", "HashGetAsync", "HGET and HMGET return values with nil for missing fields and keys");
            c.Reply(":2\r\n", "HSET", "teng:046:h", "a", "1", "b", "2");
            c.Reply("$1\r\n1\r\n", "HGET", "teng:046:h", "a");
            c.Reply("_\r\n", "HGET", "teng:046:h", "z");
            c.Reply("_\r\n", "HGET", "teng:046:missing", "a");
            c.Reply("*3\r\n$1\r\n1\r\n_\r\n$1\r\n2\r\n", "HMGET", "teng:046:h", "a", "z", "b");
            c.Reply("*2\r\n_\r\n_\r\n", "HMGET", "teng:046:missing", "a", "b");
            c.Reply("+OK\r\n", "SET", "teng:046:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HGET", "teng:046:s", "a");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HMGET", "teng:046:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-047", "HashGetAllAsync", "HGETALL, HKEYS, and HVALS return every field, value, or pair; empty when missing");
            c.Reply(":3\r\n", "HSET", "teng:047:h", "a", "1", "b", "2", "c", "3");
            c.Unordered("%3\r\n$1\r\na\r\n$1\r\n1\r\n$1\r\nb\r\n$1\r\n2\r\n$1\r\nc\r\n$1\r\n3\r\n", "HGETALL", "teng:047:h");
            c.Unordered("*3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "HKEYS", "teng:047:h");
            c.Unordered("*3\r\n$1\r\n1\r\n$1\r\n2\r\n$1\r\n3\r\n", "HVALS", "teng:047:h");
            c.Reply("%0\r\n", "HGETALL", "teng:047:missing");
            c.Reply("*0\r\n", "HKEYS", "teng:047:missing");
            c.Reply("*0\r\n", "HVALS", "teng:047:missing");
            c.Reply("+OK\r\n", "SET", "teng:047:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HGETALL", "teng:047:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-048", "HashDeleteAsync", "HDEL counts deleted fields and deletes an emptied hash");
            c.Reply(":3\r\n", "HSET", "teng:048:h", "a", "1", "b", "2", "c", "3");
            c.Reply(":1\r\n", "HDEL", "teng:048:h", "a", "z", "a");
            c.Reply(":2\r\n", "HDEL", "teng:048:h", "b", "c");
            c.Reply(":0\r\n", "EXISTS", "teng:048:h");
            c.Reply(":0\r\n", "HDEL", "teng:048:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:048:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HDEL", "teng:048:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-049", "HashExistsAsync", "HEXISTS reports a field");
            c.Reply(":1\r\n", "HSET", "teng:049:h", "a", "1");
            c.Reply(":1\r\n", "HEXISTS", "teng:049:h", "a");
            c.Reply(":0\r\n", "HEXISTS", "teng:049:h", "z");
            c.Reply(":0\r\n", "HEXISTS", "teng:049:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:049:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HEXISTS", "teng:049:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-050", "HashLengthAsync", "HLEN counts fields, 0 when missing");
            c.Reply(":2\r\n", "HSET", "teng:050:h", "a", "1", "b", "2");
            c.Reply(":2\r\n", "HLEN", "teng:050:h");
            c.Reply(":0\r\n", "HLEN", "teng:050:missing");
            c.Reply("+OK\r\n", "SET", "teng:050:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HLEN", "teng:050:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-051", "HashStringLengthAsync", "HSTRLEN is the value length, 0 for a missing field or key");
            c.Reply(":3\r\n", "HSET", "teng:051:h", "a", "hello", "n", "123", "e", "");
            c.Reply(":5\r\n", "HSTRLEN", "teng:051:h", "a");
            c.Reply(":3\r\n", "HSTRLEN", "teng:051:h", "n");
            c.Reply(":0\r\n", "HSTRLEN", "teng:051:h", "e");
            c.Reply(":0\r\n", "HSTRLEN", "teng:051:h", "z");
            c.Reply(":0\r\n", "HSTRLEN", "teng:051:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:051:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HSTRLEN", "teng:051:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-052", "HashIncrementAsync", "HINCRBY adds, detects overflow and non-integers, and keeps the field expiry");
            c.Reply(":5\r\n", "HINCRBY", "teng:052:h", "a", "5");
            c.Reply(":3\r\n", "HINCRBY", "teng:052:h", "a", "-2");
            c.Reply(":1\r\n", "HSET", "teng:052:h", "s", "abc");
            c.Reply("-ERR hash value is not an integer\r\n", "HINCRBY", "teng:052:h", "s", "1");
            c.Reply(":1\r\n", "HSET", "teng:052:h", "m", "9223372036854775807");
            c.Reply("-ERR increment or decrement would overflow\r\n", "HINCRBY", "teng:052:h", "m", "1");
            c.Reply("-ERR value is not an integer or out of range\r\n", "HINCRBY", "teng:052:h", "a", "x");
            c.Reply("*1\r\n:1\r\n", "HEXPIREAT", "teng:052:h", "4102444800", "FIELDS", "1", "a");
            c.Reply(":4\r\n", "HINCRBY", "teng:052:h", "a", "1");
            c.Reply("*1\r\n:4102444800\r\n", "HEXPIRETIME", "teng:052:h", "FIELDS", "1", "a");
            c.Reply("$1\r\n4\r\n", "HGET", "teng:052:h", "a");
            c.Reply("+OK\r\n", "SET", "teng:052:str", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HINCRBY", "teng:052:str", "a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-053", "HashIncrementFloatAsync", "HINCRBYFLOAT adds, formats like Redis, accepts exponents, and refuses non-floats and infinity");
            c.Reply("$4\r\n10.5\r\n", "HINCRBYFLOAT", "teng:053:h", "f", "10.5");
            c.Reply("$4\r\n10.6\r\n", "HINCRBYFLOAT", "teng:053:h", "f", "0.1");
            c.Reply(":1\r\n", "HSET", "teng:053:h", "e", "5.0e3");
            c.Reply("$4\r\n5200\r\n", "HINCRBYFLOAT", "teng:053:h", "e", "2.0e2");
            c.Reply(":1\r\n", "HSET", "teng:053:h", "i", "3");
            c.Reply("$3\r\n4.5\r\n", "HINCRBYFLOAT", "teng:053:h", "i", "1.5");
            c.Reply(":1\r\n", "HSET", "teng:053:h", "s", "abc");
            c.Reply("-ERR hash value is not a float\r\n", "HINCRBYFLOAT", "teng:053:h", "s", "1");
            c.Reply("-ERR value is not a valid float\r\n", "HINCRBYFLOAT", "teng:053:h", "f", "x");
            c.Reply("-ERR value is NaN or Infinity\r\n", "HINCRBYFLOAT", "teng:053:h", "f", "inf");
            c.Reply("$4\r\n10.6\r\n", "HGET", "teng:053:h", "f");
            c.Reply("+OK\r\n", "SET", "teng:053:str", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HINCRBYFLOAT", "teng:053:str", "a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-054", "HashRandomFieldAsync", "HRANDFIELD follows Redis's count rules: distinct for a positive count, repeats for a negative one");
            c.Reply(":1\r\n", "HSET", "teng:054:h", "a", "1");
            c.Reply("$1\r\na\r\n", "HRANDFIELD", "teng:054:h");
            c.Reply("*1\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "HRANDFIELD", "teng:054:h", "1", "WITHVALUES");
            c.Reply("*3\r\n$1\r\na\r\n$1\r\na\r\n$1\r\na\r\n", "HRANDFIELD", "teng:054:h", "-3");
            c.Reply("*2\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "HRANDFIELD", "teng:054:h", "-2", "WITHVALUES");
            c.Reply(":1\r\n", "HSET", "teng:054:h", "b", "2");
            c.Unordered("*2\r\n$1\r\na\r\n$1\r\nb\r\n", "HRANDFIELD", "teng:054:h", "5");
            c.Unordered("*2\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$1\r\nb\r\n$1\r\n2\r\n", "HRANDFIELD", "teng:054:h", "2", "WITHVALUES");
            c.Reply("*0\r\n", "HRANDFIELD", "teng:054:h", "0");
            c.Reply("_\r\n", "HRANDFIELD", "teng:054:missing");
            c.Reply("*0\r\n", "HRANDFIELD", "teng:054:missing", "3");
            c.Reply("*0\r\n", "HRANDFIELD", "teng:054:missing", "3", "WITHVALUES");
            c.Reply("-ERR syntax error\r\n", "HRANDFIELD", "teng:054:h", "1", "BAD");
            c.Reply("+OK\r\n", "SET", "teng:054:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HRANDFIELD", "teng:054:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-055", "HashScanAsync", "HSCAN returns every field of a small hash in one page with MATCH and NOVALUES, and rejects a bad cursor");
            c.Reply(":3\r\n", "HSET", "teng:055:h", "a", "1", "b", "2", "c", "3");
            c.Unordered("*2\r\n$1\r\n0\r\n*6\r\n$1\r\na\r\n$1\r\n1\r\n$1\r\nb\r\n$1\r\n2\r\n$1\r\nc\r\n$1\r\n3\r\n", "HSCAN", "teng:055:h", "0", "COUNT", "1000");
            c.Unordered("*2\r\n$1\r\n0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "HSCAN", "teng:055:h", "0", "MATCH", "a*", "COUNT", "1000");
            c.Unordered("*2\r\n$1\r\n0\r\n*3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "HSCAN", "teng:055:h", "0", "COUNT", "1000", "NOVALUES");
            c.Reply("*2\r\n$1\r\n0\r\n*0\r\n", "HSCAN", "teng:055:missing", "0");
            c.Reply("-ERR invalid cursor\r\n", "HSCAN", "teng:055:h", "x");
            c.Reply("+OK\r\n", "SET", "teng:055:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HSCAN", "teng:055:s", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-056", "HashGetDeleteAsync", "HGETDEL returns values, deletes the fields, and deletes an emptied hash");
            c.Reply(":2\r\n", "HSET", "teng:056:h", "a", "1", "b", "2");
            c.Reply("*2\r\n$1\r\n1\r\n_\r\n", "HGETDEL", "teng:056:h", "FIELDS", "2", "a", "z");
            c.Reply("*1\r\n$1\r\n2\r\n", "HGETDEL", "teng:056:h", "FIELDS", "1", "b");
            c.Reply(":0\r\n", "EXISTS", "teng:056:h");
            c.Reply("*1\r\n_\r\n", "HGETDEL", "teng:056:missing", "FIELDS", "1", "a");
            c.Reply("-ERR wrong number of arguments for 'hgetdel' command\r\n", "HGETDEL", "teng:056:h", "FIELDS", "0");
            c.Reply("-ERR The `numfields` parameter must match the number of arguments\r\n", "HGETDEL", "teng:056:h", "FIELDS", "2", "a");
            c.Reply("-ERR Mandatory argument FIELDS is missing or not at the right position\r\n", "HGETDEL", "teng:056:h", "BAD", "1", "a");
            c.Reply("+OK\r\n", "SET", "teng:056:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HGETDEL", "teng:056:s", "FIELDS", "1", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-057", "HashGetExAsync", "HGETEX returns values and sets or removes field expiries, deleting fields given a past time");
            c.Reply(":2\r\n", "HSET", "teng:057:h", "a", "1", "b", "2");
            c.Reply("*1\r\n$1\r\n1\r\n", "HGETEX", "teng:057:h", "EXAT", "4102444800", "FIELDS", "1", "a");
            c.Reply("*2\r\n:4102444800\r\n:-1\r\n", "HEXPIRETIME", "teng:057:h", "FIELDS", "2", "a", "b");
            c.Reply("*1\r\n$1\r\n1\r\n", "HGETEX", "teng:057:h", "PERSIST", "FIELDS", "1", "a");
            c.Reply("*1\r\n:-1\r\n", "HEXPIRETIME", "teng:057:h", "FIELDS", "1", "a");
            c.Reply("*2\r\n$1\r\n1\r\n_\r\n", "HGETEX", "teng:057:h", "FIELDS", "2", "a", "z");
            c.Reply("*1\r\n$1\r\n2\r\n", "HGETEX", "teng:057:h", "PXAT", "4102444800123", "FIELDS", "1", "b");
            c.Reply("*1\r\n:4102444800123\r\n", "HPEXPIRETIME", "teng:057:h", "FIELDS", "1", "b");
            c.Reply("*1\r\n$1\r\n1\r\n", "HGETEX", "teng:057:h", "EXAT", "1", "FIELDS", "1", "a");
            c.Reply(":0\r\n", "HEXISTS", "teng:057:h", "a");
            c.Reply("*1\r\n_\r\n", "HGETEX", "teng:057:missing", "FIELDS", "1", "a");
            c.Reply("*1\r\n$1\r\n2\r\n", "HGETEX", "teng:057:h", "EX", "0", "FIELDS", "1", "b");
            c.Reply("-ERR wrong number of arguments\r\n", "HGETEX", "teng:057:h", "FIELDS", "2", "b");
            c.Reply("+OK\r\n", "SET", "teng:057:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HGETEX", "teng:057:s", "FIELDS", "1", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-058", "HashSetExAsync", "HSETEX applies FNX and FXX to all fields at once and sets, keeps, or clears field expiries");
            c.Reply(":1\r\n", "HSETEX", "teng:058:h", "FIELDS", "2", "a", "1", "b", "2");
            c.Reply(":0\r\n", "HSETEX", "teng:058:h", "FNX", "FIELDS", "1", "a", "9");
            c.Reply(":0\r\n", "HSETEX", "teng:058:h", "FNX", "FIELDS", "2", "c", "3", "a", "9");
            c.Reply(":0\r\n", "HEXISTS", "teng:058:h", "c");
            c.Reply(":1\r\n", "HSETEX", "teng:058:h", "FXX", "FIELDS", "1", "a", "9");
            c.Reply(":0\r\n", "HSETEX", "teng:058:h", "FXX", "FIELDS", "2", "a", "8", "z", "9");
            c.Reply(":1\r\n", "HSETEX", "teng:058:h", "EXAT", "4102444800", "FIELDS", "1", "a", "7");
            c.Reply("*1\r\n:4102444800\r\n", "HEXPIRETIME", "teng:058:h", "FIELDS", "1", "a");
            c.Reply(":1\r\n", "HSETEX", "teng:058:h", "KEEPTTL", "FIELDS", "1", "a", "8");
            c.Reply("*1\r\n:4102444800\r\n", "HEXPIRETIME", "teng:058:h", "FIELDS", "1", "a");
            c.Reply(":1\r\n", "HSETEX", "teng:058:h", "FIELDS", "1", "a", "6");
            c.Reply("*1\r\n:-1\r\n", "HEXPIRETIME", "teng:058:h", "FIELDS", "1", "a");
            c.Unordered("%2\r\n$1\r\na\r\n$1\r\n6\r\n$1\r\nb\r\n$1\r\n2\r\n", "HGETALL", "teng:058:h");
            c.Reply(":0\r\n", "HSETEX", "teng:058:missing", "FXX", "FIELDS", "1", "a", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:058:missing");
            c.Reply("-ERR wrong number of arguments\r\n", "HSETEX", "teng:058:h", "FIELDS", "2", "a", "1");
            c.Reply(":1\r\n", "HSETEX", "teng:058:h", "EX", "0", "FIELDS", "1", "a", "1");
            c.Reply("+OK\r\n", "SET", "teng:058:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HSETEX", "teng:058:s", "FIELDS", "1", "a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-059", "HashFieldExpireAsync", "HEXPIRE and its variants return per-field codes for NX, XX, GT, LT, missing fields, and past times");
            c.Reply(":3\r\n", "HSET", "teng:059:h", "a", "1", "b", "2", "c", "3");
            c.Reply("*3\r\n:1\r\n:1\r\n:-2\r\n", "HEXPIREAT", "teng:059:h", "4102444800", "FIELDS", "3", "a", "b", "z");
            c.Reply("*1\r\n:0\r\n", "HEXPIREAT", "teng:059:h", "4102444900", "NX", "FIELDS", "1", "a");
            c.Reply("*2\r\n:1\r\n:0\r\n", "HEXPIREAT", "teng:059:h", "4102444900", "XX", "FIELDS", "2", "a", "c");
            c.Reply("*1\r\n:0\r\n", "HEXPIREAT", "teng:059:h", "4102444000", "GT", "FIELDS", "1", "a");
            c.Reply("*1\r\n:1\r\n", "HEXPIREAT", "teng:059:h", "4102444000", "LT", "FIELDS", "1", "a");
            c.Reply("*2\r\n:4102444000\r\n:4102444800\r\n", "HEXPIRETIME", "teng:059:h", "FIELDS", "2", "a", "b");
            c.Reply("*1\r\n:1\r\n", "HPEXPIREAT", "teng:059:h", "4102444000123", "FIELDS", "1", "b");
            c.Reply("*1\r\n:4102444000123\r\n", "HPEXPIRETIME", "teng:059:h", "FIELDS", "1", "b");
            c.Reply("*1\r\n:2\r\n", "HEXPIRE", "teng:059:h", "0", "FIELDS", "1", "c");
            c.Reply(":0\r\n", "HEXISTS", "teng:059:h", "c");
            c.Reply("*1\r\n:2\r\n", "HPEXPIRE", "teng:059:h", "0", "FIELDS", "1", "b");
            c.Reply(":1\r\n", "HLEN", "teng:059:h");
            c.Reply("*1\r\n:-2\r\n", "HEXPIRE", "teng:059:missing", "10", "FIELDS", "1", "a");
            c.Reply("-ERR wrong number of arguments for 'hexpire' command\r\n", "HEXPIRE", "teng:059:h", "10", "FIELDS", "0");
            c.Reply("-ERR wrong number of arguments\r\n", "HEXPIRE", "teng:059:h", "10", "FIELDS", "2", "a");
            c.Reply("-ERR Multiple condition flags specified\r\n", "HEXPIRE", "teng:059:h", "10", "NX", "XX", "FIELDS", "1", "a");
            c.Reply("-ERR invalid expire time, must be >= 0\r\n", "HEXPIRE", "teng:059:h", "-1", "FIELDS", "1", "a");
            c.Reply("*1\r\n:2\r\n", "HEXPIREAT", "teng:059:h", "1", "FIELDS", "1", "a");
            c.Reply(":0\r\n", "EXISTS", "teng:059:h");
            c.Reply("+OK\r\n", "SET", "teng:059:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HEXPIRE", "teng:059:s", "10", "FIELDS", "1", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-060", "HashFieldPersistAsync", "HPERSIST returns 1, -1, or -2 per field");
            c.Reply(":2\r\n", "HSET", "teng:060:h", "a", "1", "b", "2");
            c.Reply("*1\r\n:1\r\n", "HEXPIREAT", "teng:060:h", "4102444800", "FIELDS", "1", "a");
            c.Reply("*3\r\n:1\r\n:-1\r\n:-2\r\n", "HPERSIST", "teng:060:h", "FIELDS", "3", "a", "b", "z");
            c.Reply("*1\r\n:-1\r\n", "HPERSIST", "teng:060:h", "FIELDS", "1", "a");
            c.Reply("*1\r\n:-1\r\n", "HEXPIRETIME", "teng:060:h", "FIELDS", "1", "a");
            c.Reply("*1\r\n:-2\r\n", "HPERSIST", "teng:060:missing", "FIELDS", "1", "a");
            c.Reply("-ERR wrong number of arguments for 'hpersist' command\r\n", "HPERSIST", "teng:060:h", "FIELDS", "0");
            c.Reply("+OK\r\n", "SET", "teng:060:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HPERSIST", "teng:060:s", "FIELDS", "1", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-061", "HashFieldExpiryAsync", "HTTL, HPTTL, HEXPIRETIME, and HPEXPIRETIME report -2, -1, or the stored time per field");
            c.Reply(":2\r\n", "HSET", "teng:061:h", "a", "1", "b", "2");
            c.Reply("*1\r\n:1\r\n", "HPEXPIREAT", "teng:061:h", "4102444800123", "FIELDS", "1", "a");
            c.Reply("*3\r\n:4102444801\r\n:-1\r\n:-2\r\n", "HEXPIRETIME", "teng:061:h", "FIELDS", "3", "a", "b", "z");
            c.Reply("*3\r\n:4102444800123\r\n:-1\r\n:-2\r\n", "HPEXPIRETIME", "teng:061:h", "FIELDS", "3", "a", "b", "z");
            c.Pattern("\\*1\\r\\n:\\d+\\r\\n", "HTTL", "teng:061:h", "FIELDS", "1", "a");
            c.Pattern("\\*1\\r\\n:\\d+\\r\\n", "HPTTL", "teng:061:h", "FIELDS", "1", "a");
            c.Reply("*2\r\n:-1\r\n:-2\r\n", "HTTL", "teng:061:h", "FIELDS", "2", "b", "z");
            c.Reply("*1\r\n:-1\r\n", "HPTTL", "teng:061:h", "FIELDS", "1", "b");
            c.Reply("*2\r\n:-2\r\n:-2\r\n", "HTTL", "teng:061:missing", "FIELDS", "2", "a", "b");
            c.Reply("-ERR wrong number of arguments for 'httl' command\r\n", "HTTL", "teng:061:h", "FIELDS", "0");
            c.Reply("+OK\r\n", "SET", "teng:061:s", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "HTTL", "teng:061:s", "FIELDS", "1", "a");
            cases.Add(c);
        }
    }
}
