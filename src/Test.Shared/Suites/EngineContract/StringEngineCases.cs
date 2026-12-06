namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Strings.IStringEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class StringEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-001", "StringGetAsync", "GET returns the value, nil when missing, an empty string, and WRONGTYPE for another type");
            c.Reply("+OK\r\n", "SET", "teng:001:a", "hello");
            c.Reply("$5\r\nhello\r\n", "GET", "teng:001:a");
            c.Reply("_\r\n", "GET", "teng:001:missing");
            c.Reply("+OK\r\n", "SET", "teng:001:e", "");
            c.Reply("$0\r\n\r\n", "GET", "teng:001:e");
            c.Reply(":1\r\n", "RPUSH", "teng:001:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GET", "teng:001:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-002", "StringSetAsync", "SET honours NX, XX, IFEQ, GET, KEEPTTL, and expiry, and replaces a value of any type");
            c.Reply("+OK\r\n", "SET", "teng:002:a", "1");
            c.Reply("_\r\n", "SET", "teng:002:a", "2", "NX");
            c.Reply("$1\r\n1\r\n", "GET", "teng:002:a");
            c.Reply("+OK\r\n", "SET", "teng:002:a", "3", "XX");
            c.Reply("_\r\n", "SET", "teng:002:b", "1", "XX");
            c.Reply(":0\r\n", "EXISTS", "teng:002:b");
            c.Reply("_\r\n", "SET", "teng:002:b", "1", "NX", "GET");
            c.Reply("$1\r\n1\r\n", "GET", "teng:002:b");
            c.Reply("$1\r\n3\r\n", "SET", "teng:002:a", "4", "GET");
            c.Reply("+OK\r\n", "SET", "teng:002:a", "5", "IFEQ", "4");
            c.Reply("_\r\n", "SET", "teng:002:a", "6", "IFEQ", "9");
            c.Reply("$1\r\n5\r\n", "GET", "teng:002:a");
            c.Reply("+OK\r\n", "SET", "teng:002:a", "v", "EXAT", "4102444800");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:002:a");
            c.Reply("+OK\r\n", "SET", "teng:002:a", "w", "KEEPTTL");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:002:a");
            c.Reply("+OK\r\n", "SET", "teng:002:a", "z");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:002:a");
            c.Reply("+OK\r\n", "SET", "teng:002:a", "v", "PXAT", "4102444800123");
            c.Reply(":4102444800123\r\n", "PEXPIRETIME", "teng:002:a");
            c.Reply("+OK\r\n", "SET", "teng:002:p", "v", "EXAT", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:002:p");
            c.Reply(":1\r\n", "RPUSH", "teng:002:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SET", "teng:002:l", "s", "GET");
            c.Reply("+OK\r\n", "SET", "teng:002:l", "s");
            c.Reply("+string\r\n", "TYPE", "teng:002:l");
            c.Reply("$1\r\ns\r\n", "GET", "teng:002:l");
            c.Reply("-ERR invalid expire time in 'set' command\r\n", "SET", "teng:002:a", "v", "EX", "0");
            c.Reply("-ERR invalid expire time in 'set' command\r\n", "SET", "teng:002:a", "v", "EX", "-1");
            c.Reply("-ERR syntax error\r\n", "SET", "teng:002:a", "v", "NX", "XX");
            c.Reply("-ERR syntax error\r\n", "SET", "teng:002:a", "v", "EX", "10", "PX", "10");
            c.Reply("-ERR syntax error\r\n", "SET", "teng:002:a", "v", "KEEPTTL", "EX", "10");
            cases.Add(c);

            c = new EngineCase("T-ENG-003", "StringGetExAsync", "GETEX sets, changes, or removes the expiry and never creates a missing key");
            c.Reply("+OK\r\n", "SET", "teng:003:a", "v");
            c.Reply("$1\r\nv\r\n", "GETEX", "teng:003:a", "EXAT", "4102444800");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:003:a");
            c.Reply("$1\r\nv\r\n", "GETEX", "teng:003:a", "PXAT", "4102444800123");
            c.Reply(":4102444800123\r\n", "PEXPIRETIME", "teng:003:a");
            c.Reply("$1\r\nv\r\n", "GETEX", "teng:003:a");
            c.Reply(":4102444800123\r\n", "PEXPIRETIME", "teng:003:a");
            c.Reply("$1\r\nv\r\n", "GETEX", "teng:003:a", "PERSIST");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:003:a");
            c.Reply("_\r\n", "GETEX", "teng:003:missing", "EX", "10");
            c.Reply(":0\r\n", "EXISTS", "teng:003:missing");
            c.Reply("-ERR invalid expire time in 'getex' command\r\n", "GETEX", "teng:003:a", "EX", "0");
            c.Reply("-ERR syntax error\r\n", "GETEX", "teng:003:a", "EX", "10", "PERSIST");
            c.Reply("$1\r\nv\r\n", "GETEX", "teng:003:a", "EXAT", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:003:a");
            c.Reply(":1\r\n", "RPUSH", "teng:003:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GETEX", "teng:003:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-004", "StringGetDeleteAsync", "GETDEL returns the value and deletes the key, nil when missing, WRONGTYPE without deleting");
            c.Reply("+OK\r\n", "SET", "teng:004:a", "v");
            c.Reply("$1\r\nv\r\n", "GETDEL", "teng:004:a");
            c.Reply(":0\r\n", "EXISTS", "teng:004:a");
            c.Reply("_\r\n", "GETDEL", "teng:004:a");
            c.Reply(":1\r\n", "HSET", "teng:004:h", "f", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GETDEL", "teng:004:h");
            c.Reply(":1\r\n", "EXISTS", "teng:004:h");
            cases.Add(c);

            c = new EngineCase("T-ENG-005", "StringMultiGetAsync", "MGET returns values in order with nil for missing keys and keys of another type");
            c.Reply("+OK\r\n", "MSET", "teng:005:a", "1", "teng:005:b", "2");
            c.Reply(":1\r\n", "RPUSH", "teng:005:l", "x");
            c.Reply("*5\r\n$1\r\n1\r\n_\r\n_\r\n$1\r\n2\r\n$1\r\n1\r\n", "MGET", "teng:005:a", "teng:005:missing", "teng:005:l", "teng:005:b", "teng:005:a");
            cases.Add(c);

            c = new EngineCase("T-ENG-006", "StringMultiSetAsync", "MSET replaces any type, MSETNX is all or nothing, MSETEX applies NX, XX, and expiry to every key");
            c.Reply(":1\r\n", "RPUSH", "teng:006:l", "x");
            c.Reply("+OK\r\n", "MSET", "teng:006:a", "1", "teng:006:l", "2");
            c.Reply("+string\r\n", "TYPE", "teng:006:l");
            c.Reply("*2\r\n$1\r\n1\r\n$1\r\n2\r\n", "MGET", "teng:006:a", "teng:006:l");
            c.Reply(":0\r\n", "MSETNX", "teng:006:a", "3", "teng:006:c", "4");
            c.Reply(":0\r\n", "EXISTS", "teng:006:c");
            c.Reply(":1\r\n", "MSETNX", "teng:006:c", "3", "teng:006:d", "4");
            c.Reply("*2\r\n$1\r\n3\r\n$1\r\n4\r\n", "MGET", "teng:006:c", "teng:006:d");
            c.Reply(":1\r\n", "MSETEX", "2", "teng:006:e", "a", "teng:006:f", "b", "EXAT", "4102444800");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:006:f");
            c.Reply(":0\r\n", "MSETEX", "2", "teng:006:e", "x", "teng:006:g", "y", "NX");
            c.Reply(":0\r\n", "EXISTS", "teng:006:g");
            c.Reply(":0\r\n", "MSETEX", "2", "teng:006:g", "x", "teng:006:h", "y", "XX");
            c.Reply(":0\r\n", "EXISTS", "teng:006:g");
            c.Reply(":1\r\n", "MSETEX", "2", "teng:006:e", "p", "teng:006:f", "q", "XX", "KEEPTTL");
            c.Reply("*2\r\n$1\r\np\r\n$1\r\nq\r\n", "MGET", "teng:006:e", "teng:006:f");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:006:e");
            c.Reply(":1\r\n", "MSETEX", "1", "teng:006:e", "r");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:006:e");
            c.Reply("-ERR wrong number of arguments for 'mset' command\r\n", "MSET", "teng:006:a");
            c.Reply("-ERR wrong number of key-value pairs\r\n", "MSETEX", "2", "teng:006:a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-007", "StringLengthAsync", "STRLEN counts bytes, including integers stored compactly, and is 0 when missing");
            c.Reply("+OK\r\n", "SET", "teng:007:a", "hello");
            c.Reply(":5\r\n", "STRLEN", "teng:007:a");
            c.Reply(":0\r\n", "STRLEN", "teng:007:missing");
            c.Reply("+OK\r\n", "SET", "teng:007:n", "12345");
            c.Reply(":5\r\n", "STRLEN", "teng:007:n");
            c.Reply(":12346\r\n", "INCR", "teng:007:n");
            c.Reply(":5\r\n", "STRLEN", "teng:007:n");
            c.Reply("+OK\r\n", "SET", "teng:007:e", "");
            c.Reply(":0\r\n", "STRLEN", "teng:007:e");
            c.Reply(":1\r\n", "RPUSH", "teng:007:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "STRLEN", "teng:007:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-008", "StringAppendAsync", "APPEND creates the key, returns the new length, and appends to integers as text");
            c.Reply(":3\r\n", "APPEND", "teng:008:a", "hel");
            c.Reply(":5\r\n", "APPEND", "teng:008:a", "lo");
            c.Reply("$5\r\nhello\r\n", "GET", "teng:008:a");
            c.Reply(":5\r\n", "APPEND", "teng:008:a", "");
            c.Reply("+OK\r\n", "SET", "teng:008:n", "10");
            c.Reply(":3\r\n", "APPEND", "teng:008:n", "5");
            c.Reply("$3\r\n105\r\n", "GET", "teng:008:n");
            c.Reply(":106\r\n", "INCR", "teng:008:n");
            c.Reply("+OK\r\n", "SET", "teng:008:t", "v", "EXAT", "4102444800");
            c.Reply(":2\r\n", "APPEND", "teng:008:t", "w");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:008:t");
            c.Reply(":1\r\n", "LPUSH", "teng:008:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "APPEND", "teng:008:l", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-009", "StringGetRangeAsync", "GETRANGE and SUBSTR clamp offsets, count from the end, and return empty rather than nil");
            c.Reply("+OK\r\n", "SET", "teng:009:a", "This is a string");
            c.Reply("$4\r\nThis\r\n", "GETRANGE", "teng:009:a", "0", "3");
            c.Reply("$3\r\ning\r\n", "GETRANGE", "teng:009:a", "-3", "-1");
            c.Reply("$16\r\nThis is a string\r\n", "GETRANGE", "teng:009:a", "0", "-1");
            c.Reply("$6\r\nstring\r\n", "GETRANGE", "teng:009:a", "10", "100");
            c.Reply("$0\r\n\r\n", "GETRANGE", "teng:009:a", "5", "2");
            c.Reply("$3\r\nThi\r\n", "GETRANGE", "teng:009:a", "-100", "2");
            c.Reply("$0\r\n\r\n", "GETRANGE", "teng:009:a", "-1", "-5");
            c.Reply("$0\r\n\r\n", "GETRANGE", "teng:009:missing", "0", "-1");
            c.Reply("$4\r\nThis\r\n", "SUBSTR", "teng:009:a", "0", "3");
            c.Reply("+OK\r\n", "SET", "teng:009:n", "12345");
            c.Reply("$2\r\n23\r\n", "GETRANGE", "teng:009:n", "1", "2");
            c.Reply("-ERR value is not an integer or out of range\r\n", "GETRANGE", "teng:009:a", "0", "x");
            c.Reply(":1\r\n", "RPUSH", "teng:009:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GETRANGE", "teng:009:l", "0", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-010", "StringSetRangeAsync", "SETRANGE overwrites at an offset, zero-pads, creates nothing for an empty value, and checks bounds");
            c.Reply("+OK\r\n", "SET", "teng:010:a", "Hello World");
            c.Reply(":11\r\n", "SETRANGE", "teng:010:a", "6", "Redis");
            c.Reply("$11\r\nHello Redis\r\n", "GET", "teng:010:a");
            c.Reply(":6\r\n", "SETRANGE", "teng:010:b", "5", "x");
            c.Reply("$6\r\n\u0000\u0000\u0000\u0000\u0000x\r\n", "GET", "teng:010:b");
            c.Reply(":0\r\n", "SETRANGE", "teng:010:c", "3", "");
            c.Reply(":0\r\n", "EXISTS", "teng:010:c");
            c.Reply(":11\r\n", "SETRANGE", "teng:010:a", "0", "");
            c.Reply("+OK\r\n", "SET", "teng:010:n", "123");
            c.Reply(":3\r\n", "SETRANGE", "teng:010:n", "1", "x");
            c.Reply("$3\r\n1x3\r\n", "GET", "teng:010:n");
            c.Reply("-ERR offset is out of range\r\n", "SETRANGE", "teng:010:a", "-1", "x");
            c.Reply("-ERR value is not an integer or out of range\r\n", "SETRANGE", "teng:010:a", "x", "x");
            c.Reply(":1\r\n", "RPUSH", "teng:010:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SETRANGE", "teng:010:l", "0", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-011", "StringIncrementAsync", "INCR, DECR, INCRBY, and DECRBY parse strictly, detect overflow, and keep the expiry");
            c.Reply(":1\r\n", "INCR", "teng:011:a");
            c.Reply(":11\r\n", "INCRBY", "teng:011:a", "10");
            c.Reply(":10\r\n", "DECR", "teng:011:a");
            c.Reply(":5\r\n", "DECRBY", "teng:011:a", "5");
            c.Reply("$1\r\n5\r\n", "GET", "teng:011:a");
            c.Reply(":-4\r\n", "INCRBY", "teng:011:a", "-9");
            c.Reply("+OK\r\n", "SET", "teng:011:a", "9223372036854775807");
            c.Reply("-ERR increment or decrement would overflow\r\n", "INCR", "teng:011:a");
            c.Reply("$19\r\n9223372036854775807\r\n", "GET", "teng:011:a");
            c.Reply("+OK\r\n", "SET", "teng:011:m", "-9223372036854775808");
            c.Reply("-ERR increment or decrement would overflow\r\n", "DECR", "teng:011:m");
            c.Reply("-ERR decrement would overflow\r\n", "DECRBY", "teng:011:a", "-9223372036854775808");
            c.Reply("+OK\r\n", "SET", "teng:011:s", "abc");
            c.Reply("-ERR value is not an integer or out of range\r\n", "INCR", "teng:011:s");
            c.Reply("+OK\r\n", "SET", "teng:011:sp", " 1");
            c.Reply("-ERR value is not an integer or out of range\r\n", "INCR", "teng:011:sp");
            c.Reply("+OK\r\n", "SET", "teng:011:z", "007");
            c.Reply("-ERR value is not an integer or out of range\r\n", "INCR", "teng:011:z");
            c.Reply("+OK\r\n", "SET", "teng:011:e", "5", "EXAT", "4102444800");
            c.Reply(":6\r\n", "INCR", "teng:011:e");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:011:e");
            c.Reply("-ERR value is not an integer or out of range\r\n", "INCRBY", "teng:011:a", "x");
            c.Reply("-ERR value is not an integer or out of range\r\n", "INCRBY", "teng:011:a", "1.5");
            c.Reply(":1\r\n", "RPUSH", "teng:011:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "INCR", "teng:011:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-012", "StringIncrementFloatAsync", "INCRBYFLOAT adds, formats like Redis, accepts exponents, keeps the expiry, and refuses NaN and infinity");
            c.Reply("+OK\r\n", "SET", "teng:012:a", "10.50");
            c.Reply("$4\r\n10.6\r\n", "INCRBYFLOAT", "teng:012:a", "0.1");
            c.Reply("$3\r\n5.6\r\n", "INCRBYFLOAT", "teng:012:a", "-5");
            c.Reply("$3\r\n5.6\r\n", "GET", "teng:012:a");
            c.Reply("+OK\r\n", "SET", "teng:012:b", "5.0e3");
            c.Reply("$4\r\n5200\r\n", "INCRBYFLOAT", "teng:012:b", "2.0e2");
            c.Reply("$1\r\n3\r\n", "INCRBYFLOAT", "teng:012:m", "3");
            c.Reply("$1\r\n3\r\n", "GET", "teng:012:m");
            c.Reply("$5\r\n3.001\r\n", "INCRBYFLOAT", "teng:012:m", "1e-3");
            c.Reply("+OK\r\n", "SET", "teng:012:i", "7");
            c.Reply("$3\r\n7.5\r\n", "INCRBYFLOAT", "teng:012:i", "0.5");
            c.Reply("+OK\r\n", "SET", "teng:012:e", "1", "EXAT", "4102444800");
            c.Reply("$1\r\n2\r\n", "INCRBYFLOAT", "teng:012:e", "1");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:012:e");
            c.Reply("-ERR value is not a valid float\r\n", "INCRBYFLOAT", "teng:012:a", "abc");
            c.Reply("-ERR increment would produce NaN or Infinity\r\n", "INCRBYFLOAT", "teng:012:a", "inf");
            c.Reply("-ERR value is not a valid float\r\n", "INCRBYFLOAT", "teng:012:a", "nan");
            c.Reply("+OK\r\n", "SET", "teng:012:s", "abc");
            c.Reply("-ERR value is not a valid float\r\n", "INCRBYFLOAT", "teng:012:s", "1");
            c.Reply(":1\r\n", "RPUSH", "teng:012:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "INCRBYFLOAT", "teng:012:l", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-013", "StringIncrementExAsync", "INCREX increments within bounds, refusing or saturating, and sets, keeps, or removes the expiry");
            c.Reply("*2\r\n:1\r\n:1\r\n", "INCREX", "teng:013:a");
            c.Reply("*2\r\n:6\r\n:5\r\n", "INCREX", "teng:013:a", "BYINT", "5");
            c.Reply("*2\r\n:6\r\n:0\r\n", "INCREX", "teng:013:a", "BYINT", "10", "UBOUND", "12");
            c.Reply("$1\r\n6\r\n", "GET", "teng:013:a");
            c.Reply("*2\r\n:12\r\n:6\r\n", "INCREX", "teng:013:a", "BYINT", "10", "UBOUND", "12", "SATURATE");
            c.Reply("*2\r\n:0\r\n:-12\r\n", "INCREX", "teng:013:a", "BYINT", "-100", "LBOUND", "0", "SATURATE", "EXAT", "4102444800");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:013:a");
            c.Reply("*2\r\n:1\r\n:1\r\n", "INCREX", "teng:013:a", "BYINT", "1", "ENX", "EX", "100");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:013:a");
            c.Reply("*2\r\n:2\r\n:1\r\n", "INCREX", "teng:013:a", "BYINT", "1");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:013:a");
            c.Reply("*2\r\n:3\r\n:1\r\n", "INCREX", "teng:013:a", "BYINT", "1", "PERSIST");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:013:a");
            c.Reply("*2\r\n:4\r\n:1\r\n", "INCREX", "teng:013:a", "BYINT", "1", "ENX", "EXAT", "4102444800");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:013:a");
            c.Reply("*2\r\n,1.5\r\n,1.5\r\n", "INCREX", "teng:013:f", "BYFLOAT", "1.5");
            c.Reply("*2\r\n,2\r\n,0.5\r\n", "INCREX", "teng:013:f", "BYFLOAT", "1.5", "UBOUND", "2", "SATURATE");
            c.Reply("*2\r\n,2\r\n,0\r\n", "INCREX", "teng:013:f", "BYFLOAT", "1.5", "UBOUND", "2");
            c.Reply("$1\r\n2\r\n", "GET", "teng:013:f");
            c.Reply("+OK\r\n", "SET", "teng:013:s", "abc");
            c.Reply("-ERR value is not an integer or out of range\r\n", "INCREX", "teng:013:s");
            c.Reply("-ERR Increment is not an integer or out of range\r\n", "INCREX", "teng:013:a", "BYINT", "x");
            c.Reply("-ERR LBOUND can't be greater than UBOUND\r\n", "INCREX", "teng:013:a", "LBOUND", "10", "UBOUND", "1");
            c.Reply(":1\r\n", "RPUSH", "teng:013:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "INCREX", "teng:013:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-014", "StringLcsAsync", "LCS returns the subsequence, its length, and match indexes with MINMATCHLEN and WITHMATCHLEN");
            c.Reply("+OK\r\n", "MSET", "teng:014:a", "ohmytext", "teng:014:b", "mynewtext");
            c.Reply("$6\r\nmytext\r\n", "LCS", "teng:014:a", "teng:014:b");
            c.Reply(":6\r\n", "LCS", "teng:014:a", "teng:014:b", "LEN");
            c.Reply("%2\r\n$7\r\nmatches\r\n*2\r\n*2\r\n*2\r\n:4\r\n:7\r\n*2\r\n:5\r\n:8\r\n*2\r\n*2\r\n:2\r\n:3\r\n*2\r\n:0\r\n:1\r\n$3\r\nlen\r\n:6\r\n", "LCS", "teng:014:a", "teng:014:b", "IDX");
            c.Reply("%2\r\n$7\r\nmatches\r\n*1\r\n*3\r\n*2\r\n:4\r\n:7\r\n*2\r\n:5\r\n:8\r\n:4\r\n$3\r\nlen\r\n:6\r\n", "LCS", "teng:014:a", "teng:014:b", "IDX", "MINMATCHLEN", "4", "WITHMATCHLEN");
            c.Reply("%2\r\n$7\r\nmatches\r\n*2\r\n*3\r\n*2\r\n:4\r\n:7\r\n*2\r\n:5\r\n:8\r\n:4\r\n*3\r\n*2\r\n:2\r\n:3\r\n*2\r\n:0\r\n:1\r\n:2\r\n$3\r\nlen\r\n:6\r\n", "LCS", "teng:014:a", "teng:014:b", "IDX", "WITHMATCHLEN");
            c.Reply("$0\r\n\r\n", "LCS", "teng:014:a", "teng:014:missing");
            c.Reply(":0\r\n", "LCS", "teng:014:missing", "teng:014:missing2", "LEN");
            c.Reply("-ERR If you want both the length and indexes, please just use IDX.\r\n", "LCS", "teng:014:a", "teng:014:b", "LEN", "IDX");
            c.Reply(":1\r\n", "RPUSH", "teng:014:l", "x");
            c.Reply("-ERR The specified keys must contain string values\r\n", "LCS", "teng:014:a", "teng:014:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-015", "StringDeleteIfAsync", "DELEX deletes any type unconditionally and a string only when IFEQ, IFNE, IFDEQ, or IFDNE holds");
            c.Reply("+OK\r\n", "SET", "teng:015:d", "hello");
            c.Reply(":0\r\n", "DELEX", "teng:015:d", "IFEQ", "nope");
            c.Reply(":0\r\n", "DELEX", "teng:015:d", "IFNE", "hello");
            c.Reply(":0\r\n", "DELEX", "teng:015:d", "IFDEQ", "0000000000000000");
            c.Reply(":0\r\n", "DELEX", "teng:015:d", "IFDNE", "9555e8555c62dcfd");
            c.Reply(":1\r\n", "EXISTS", "teng:015:d");
            c.Reply(":1\r\n", "DELEX", "teng:015:d", "IFDEQ", "9555E8555C62DCFD");
            c.Reply(":0\r\n", "EXISTS", "teng:015:d");
            c.Reply("+OK\r\n", "SET", "teng:015:d", "hello");
            c.Reply(":1\r\n", "DELEX", "teng:015:d", "IFNE", "other");
            c.Reply("+OK\r\n", "SET", "teng:015:d", "hello");
            c.Reply(":1\r\n", "DELEX", "teng:015:d", "IFEQ", "hello");
            c.Reply(":0\r\n", "DELEX", "teng:015:d");
            c.Reply(":0\r\n", "DELEX", "teng:015:d", "IFEQ", "hello");
            c.Reply(":1\r\n", "RPUSH", "teng:015:l", "x");
            c.Reply("-ERR Key should be of string type if conditions are specified\r\n", "DELEX", "teng:015:l", "IFEQ", "x");
            c.Reply(":1\r\n", "DELEX", "teng:015:l");
            c.Reply(":0\r\n", "EXISTS", "teng:015:l");
            c.Reply("+OK\r\n", "SET", "teng:015:d", "hello");
            c.Reply("-ERR must be exactly 16 hexadecimal characters\r\n", "DELEX", "teng:015:d", "IFDEQ", "zz");
            c.Reply("-ERR Invalid condition. Use IFEQ, IFNE, IFDEQ, or IFDNE\r\n", "DELEX", "teng:015:d", "IFXX", "v");
            cases.Add(c);

            c = new EngineCase("T-ENG-016", "StringDigestAsync", "DIGEST returns the XXH3-64 digest as 16 lowercase hex characters, nil when missing");
            c.Reply("+OK\r\n", "SET", "teng:016:a", "hello");
            c.Reply("$16\r\n9555e8555c62dcfd\r\n", "DIGEST", "teng:016:a");
            c.Reply("_\r\n", "DIGEST", "teng:016:missing");
            c.Reply("+OK\r\n", "SET", "teng:016:n", "123");
            c.Reply("$16\r\n404a763b3f4c8c9a\r\n", "DIGEST", "teng:016:n");
            c.Reply("+OK\r\n", "SET", "teng:016:e", "");
            c.Reply("$16\r\n2d06800538d394c2\r\n", "DIGEST", "teng:016:e");
            c.Reply(":1\r\n", "RPUSH", "teng:016:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "DIGEST", "teng:016:l");
            cases.Add(c);
        }
    }
}
