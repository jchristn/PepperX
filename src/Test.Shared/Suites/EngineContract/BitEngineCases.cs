namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Bits.IBitEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class BitEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-017", "BitSetAsync", "SETBIT returns the old bit, grows the string, and checks the offset and bit value");
            c.Reply(":0\r\n", "SETBIT", "teng:017:a", "7", "1");
            c.Reply(":1\r\n", "SETBIT", "teng:017:a", "7", "0");
            c.Reply(":0\r\n", "SETBIT", "teng:017:a", "7", "1");
            c.Reply(":0\r\n", "SETBIT", "teng:017:a", "100", "1");
            c.Reply(":13\r\n", "STRLEN", "teng:017:a");
            c.Reply("$13\r\n\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0008\r\n", "GET", "teng:017:a");
            c.Reply("-ERR bit is not an integer or out of range\r\n", "SETBIT", "teng:017:a", "1", "2");
            c.Reply("-ERR bit offset is not an integer or out of range\r\n", "SETBIT", "teng:017:a", "-1", "1");
            c.Reply("+OK\r\n", "SET", "teng:017:s", "`");
            c.Reply(":0\r\n", "SETBIT", "teng:017:s", "7", "1");
            c.Reply("$1\r\na\r\n", "GET", "teng:017:s");
            c.Reply(":1\r\n", "RPUSH", "teng:017:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SETBIT", "teng:017:l", "0", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-018", "BitGetAsync", "GETBIT reads a bit, 0 past the end or for a missing key");
            c.Reply("+OK\r\n", "SET", "teng:018:a", "`");
            c.Reply(":0\r\n", "GETBIT", "teng:018:a", "0");
            c.Reply(":1\r\n", "GETBIT", "teng:018:a", "1");
            c.Reply(":1\r\n", "GETBIT", "teng:018:a", "2");
            c.Reply(":0\r\n", "GETBIT", "teng:018:a", "1000");
            c.Reply(":0\r\n", "GETBIT", "teng:018:missing", "0");
            c.Reply("-ERR bit offset is not an integer or out of range\r\n", "GETBIT", "teng:018:a", "-1");
            c.Reply(":1\r\n", "RPUSH", "teng:018:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GETBIT", "teng:018:l", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-019", "BitCountAsync", "BITCOUNT counts set bits over byte and bit ranges, negative offsets included");
            c.Reply("+OK\r\n", "SET", "teng:019:a", "foobar");
            c.Reply(":26\r\n", "BITCOUNT", "teng:019:a");
            c.Reply(":4\r\n", "BITCOUNT", "teng:019:a", "0", "0");
            c.Reply(":6\r\n", "BITCOUNT", "teng:019:a", "1", "1");
            c.Reply(":6\r\n", "BITCOUNT", "teng:019:a", "1", "1", "BYTE");
            c.Reply(":17\r\n", "BITCOUNT", "teng:019:a", "5", "30", "BIT");
            c.Reply(":7\r\n", "BITCOUNT", "teng:019:a", "-2", "-1");
            c.Reply(":0\r\n", "BITCOUNT", "teng:019:a", "3", "1");
            c.Reply(":26\r\n", "BITCOUNT", "teng:019:a", "0", "100");
            c.Reply(":0\r\n", "BITCOUNT", "teng:019:missing");
            c.Reply(":0\r\n", "BITCOUNT", "teng:019:missing", "0", "1");
            c.Reply("-ERR syntax error\r\n", "BITCOUNT", "teng:019:a", "0");
            c.Reply("-ERR syntax error\r\n", "BITCOUNT", "teng:019:a", "0", "1", "WORD");
            c.Reply(":1\r\n", "RPUSH", "teng:019:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BITCOUNT", "teng:019:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-020", "BitPositionAsync", "BITPOS finds the first 1 or 0 bit in byte and bit ranges, with Redis's end-of-string rules");
            c.Reply(":0\r\n", "SETBIT", "teng:020:a", "3", "1");
            c.Reply(":0\r\n", "SETBIT", "teng:020:a", "17", "1");
            c.Reply(":3\r\n", "BITPOS", "teng:020:a", "1");
            c.Reply(":0\r\n", "BITPOS", "teng:020:a", "0");
            c.Reply(":17\r\n", "BITPOS", "teng:020:a", "1", "1");
            c.Reply(":17\r\n", "BITPOS", "teng:020:a", "1", "2", "-1", "BYTE");
            c.Reply(":17\r\n", "BITPOS", "teng:020:a", "1", "4", "20", "BIT");
            c.Reply(":0\r\n", "BITPOS", "teng:020:a", "0", "0", "-1");
            c.Reply("*1\r\n:0\r\n", "BITFIELD", "teng:020:f", "SET", "u8", "0", "255");
            c.Reply(":8\r\n", "BITPOS", "teng:020:f", "0");
            c.Reply(":8\r\n", "BITPOS", "teng:020:f", "0", "0");
            c.Reply(":-1\r\n", "BITPOS", "teng:020:f", "0", "0", "0");
            c.Reply(":0\r\n", "BITPOS", "teng:020:missing", "0");
            c.Reply(":-1\r\n", "BITPOS", "teng:020:missing", "1");
            c.Reply("-ERR The bit argument must be 1 or 0.\r\n", "BITPOS", "teng:020:a", "2");
            c.Reply(":1\r\n", "RPUSH", "teng:020:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BITPOS", "teng:020:l", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-021", "BitOperationAsync", "BITOP AND, OR, XOR, NOT, DIFF, and ONE pad sources, store the result, and delete an empty result");
            c.Reply("+OK\r\n", "SET", "teng:021:a", "foobar");
            c.Reply("+OK\r\n", "SET", "teng:021:b", "abcdef");
            c.Reply(":6\r\n", "BITOP", "AND", "teng:021:d", "teng:021:a", "teng:021:b");
            c.Reply("$6\r\n`bc`ab\r\n", "GET", "teng:021:d");
            c.Reply(":6\r\n", "BITOP", "OR", "teng:021:d", "teng:021:a", "teng:021:b");
            c.Reply("$6\r\ngoofev\r\n", "GET", "teng:021:d");
            c.Reply(":6\r\n", "BITOP", "XOR", "teng:021:d", "teng:021:a", "teng:021:b");
            c.Reply("$6\r\n\u0007\r\u000C\u0006\u0004\u0014\r\n", "GET", "teng:021:d");
            c.Reply(":6\r\n", "BITOP", "NOT", "teng:021:d", "teng:021:a");
            c.Reply("$6\r\n\u0099\u0090\u0090\u009D\u009E\u008D\r\n", "GET", "teng:021:d");
            c.Reply("+OK\r\n", "SET", "teng:021:c", "ab");
            c.Reply(":6\r\n", "BITOP", "AND", "teng:021:d", "teng:021:a", "teng:021:c");
            c.Reply("$6\r\n`b\u0000\u0000\u0000\u0000\r\n", "GET", "teng:021:d");
            c.Reply(":6\r\n", "BITOP", "DIFF", "teng:021:d", "teng:021:a", "teng:021:b");
            c.Reply("$6\r\n\u0006\r\u000C\u0002\u0000\u0010\r\n", "GET", "teng:021:d");
            c.Reply(":6\r\n", "BITOP", "ONE", "teng:021:d", "teng:021:a", "teng:021:b", "teng:021:c");
            c.Reply("$6\r\n\u0006\r\u000C\u0006\u0004\u0014\r\n", "GET", "teng:021:d");
            c.Reply("-ERR BITOP NOT must be called with a single source key.\r\n", "BITOP", "NOT", "teng:021:d", "teng:021:a", "teng:021:b");
            c.Reply(":0\r\n", "BITOP", "AND", "teng:021:d", "teng:021:missing");
            c.Reply(":0\r\n", "EXISTS", "teng:021:d");
            c.Reply(":1\r\n", "RPUSH", "teng:021:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BITOP", "AND", "teng:021:d", "teng:021:l");
            c.Reply("-ERR syntax error\r\n", "BITOP", "NAND", "teng:021:d", "teng:021:a");
            cases.Add(c);

            c = new EngineCase("T-ENG-022", "BitFieldAsync", "BITFIELD runs GET, SET, and INCRBY with WRAP, SAT, and FAIL overflow; BITFIELD_RO refuses writes");
            c.Reply("*3\r\n:0\r\n:100\r\n:-56\r\n", "BITFIELD", "teng:022:a", "SET", "i8", "0", "100", "GET", "i8", "0", "INCRBY", "i8", "0", "100");
            c.Reply("*1\r\n:44\r\n", "BITFIELD", "teng:022:a", "OVERFLOW", "SAT", "INCRBY", "i8", "0", "100");
            c.Reply("*1\r\n:45\r\n", "BITFIELD", "teng:022:a", "OVERFLOW", "FAIL", "INCRBY", "i8", "0", "1");
            c.Reply("*1\r\n:1\r\n", "BITFIELD", "teng:022:a", "OVERFLOW", "WRAP", "INCRBY", "u2", "100", "5");
            c.Reply("*3\r\n:2\r\n:13\r\n:3242591731706757120\r\n", "BITFIELD", "teng:022:a", "GET", "u4", "0", "GET", "u4", "#1", "GET", "i64", "0");
            c.Reply("*2\r\n:45\r\n:45\r\n", "BITFIELD_RO", "teng:022:a", "GET", "i8", "0", "GET", "u8", "#0");
            c.Reply("-ERR BITFIELD_RO only supports the GET subcommand\r\n", "BITFIELD_RO", "teng:022:a", "SET", "i8", "0", "1");
            c.Reply("*1\r\n:0\r\n", "BITFIELD", "teng:022:missing", "GET", "u8", "0");
            c.Reply(":0\r\n", "EXISTS", "teng:022:missing");
            c.Reply("-ERR Invalid bitfield type. Use something like i16 u8. Note that u64 is not supported but i64 is.\r\n", "BITFIELD", "teng:022:a", "GET", "u64", "0");
            c.Reply("-ERR bit offset is not an integer or out of range\r\n", "BITFIELD", "teng:022:a", "GET", "i8", "-1");
            c.Reply("*0\r\n", "BITFIELD", "teng:022:a");
            c.Reply("$13\r\n-\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0004\r\n", "GET", "teng:022:a");
            c.Reply(":1\r\n", "RPUSH", "teng:022:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BITFIELD", "teng:022:l", "GET", "u8", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-023", "BitRangeIntArrayAsync", "BITRANGEINTARRAY lists set or clear bit offsets in byte and bit ranges with LIMIT");
            c.Reply(":0\r\n", "SETBIT", "teng:023:b", "1", "1");
            c.Reply(":0\r\n", "SETBIT", "teng:023:b", "9", "1");
            c.Reply(":0\r\n", "SETBIT", "teng:023:b", "10", "1");
            c.Reply("*3\r\n:1\r\n:9\r\n:10\r\n", "BITRANGEINTARRAY", "teng:023:b", "0", "-1");
            c.Reply("*3\r\n:1\r\n:9\r\n:10\r\n", "BITRANGEINTARRAY", "teng:023:b", "0", "-1", "BIT");
            c.Reply("*1\r\n:1\r\n", "BITRANGEINTARRAY", "teng:023:b", "0", "0");
            c.Reply("*2\r\n:9\r\n:10\r\n", "BITRANGEINTARRAY", "teng:023:b", "8", "20", "BIT");
            c.Reply("*2\r\n:1\r\n:9\r\n", "BITRANGEINTARRAY", "teng:023:b", "0", "-1", "BIT", "LIMIT", "2");
            c.Reply("*1\r\n:1\r\n", "BITRANGEINTARRAY", "teng:023:b", "0", "-1", "LIMIT", "1");
            c.Reply("*7\r\n:0\r\n:2\r\n:3\r\n:4\r\n:5\r\n:6\r\n:7\r\n", "BITRANGEINTARRAY", "teng:023:b", "0", "0", "ZEROS");
            c.Reply("*3\r\n:2\r\n:3\r\n:4\r\n", "BITRANGEINTARRAY", "teng:023:b", "2", "9", "BIT", "ZEROS", "LIMIT", "3");
            c.Reply("*0\r\n", "BITRANGEINTARRAY", "teng:023:missing", "0", "-1");
            c.Reply("-ERR value is not an integer or out of range\r\n", "BITRANGEINTARRAY", "teng:023:b", "x", "1");
            c.Reply(":1\r\n", "RPUSH", "teng:023:l", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "BITRANGEINTARRAY", "teng:023:l", "0", "-1");
            cases.Add(c);
        }
    }
}
