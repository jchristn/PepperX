namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Streams.IStreamEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class StreamEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-112", "StreamAddAsync", "XADD takes explicit and partial ids, refuses ids at or below the top, honours NOMKSTREAM and MAXLEN, and validates");
            c.Reply("$3\r\n1-1\r\n", "XADD", "teng:112:s", "1-1", "a", "1");
            c.Reply("$3\r\n1-2\r\n", "XADD", "teng:112:s", "1-*", "b", "2");
            c.Reply("-ERR The ID specified in XADD is equal or smaller than the target stream top item\r\n", "XADD", "teng:112:s", "1-1", "c", "3");
            c.Reply("-ERR The ID specified in XADD must be greater than 0-0\r\n", "XADD", "teng:112:s", "0-0", "c", "3");
            c.Reply("_\r\n", "XADD", "teng:112:n", "NOMKSTREAM", "1-1", "a", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:112:n");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:112:s", "2", "c", "3");
            c.Reply("$3\r\n5-0\r\n", "XADD", "teng:112:s", "MAXLEN", "2", "5-0", "d", "4");
            c.Reply("*2\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\nc\r\n$1\r\n3\r\n*2\r\n$3\r\n5-0\r\n*2\r\n$1\r\nd\r\n$1\r\n4\r\n", "XRANGE", "teng:112:s", "-", "+");
            c.Reply("$3\r\n6-0\r\n", "XADD", "teng:112:s", "MAXLEN", "=", "1", "6-0", "e", "5");
            c.Reply(":1\r\n", "XLEN", "teng:112:s");
            c.Reply("$3\r\n7-0\r\n", "XADD", "teng:112:s", "KEEPREF", "7-0", "f", "6");
            c.Reply("-ERR wrong number of arguments for 'xadd' command\r\n", "XADD", "teng:112:s", "8-0", "a");
            c.Reply("-ERR Invalid stream ID specified as stream command argument\r\n", "XADD", "teng:112:s", "bad", "a", "1");
            c.Reply("$41\r\n18446744073709551615-18446744073709551615\r\n", "XADD", "teng:112:s", "18446744073709551615-18446744073709551615", "g", "7");
            c.Reply("-ERR The stream has exhausted the last possible ID, unable to add more items\r\n", "XADD", "teng:112:s", "18446744073709551615-*", "h", "8");
            c.Reply("$3\r\n0-1\r\n", "XADD", "teng:112:e", "0-1", "a", "1");
            c.Reply("-ERR wrong number of arguments for 'xadd' command\r\n", "XADD", "teng:112:s", "NOMKSTREAM");
            c.Reply("+OK\r\n", "SET", "teng:112:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XADD", "teng:112:str", "1-1", "a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-113", "StreamTrimAsync", "XTRIM by MAXLEN and MINID returns the entries removed");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:113:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:113:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:113:s", "3-0", "a", "3");
            c.Reply("$3\r\n4-0\r\n", "XADD", "teng:113:s", "4-0", "a", "4");
            c.Reply("$3\r\n5-0\r\n", "XADD", "teng:113:s", "5-0", "a", "5");
            c.Reply(":2\r\n", "XTRIM", "teng:113:s", "MAXLEN", "3");
            c.Reply(":1\r\n", "XTRIM", "teng:113:s", "MINID", "4-0");
            c.Reply("*2\r\n*2\r\n$3\r\n4-0\r\n*2\r\n$1\r\na\r\n$1\r\n4\r\n*2\r\n$3\r\n5-0\r\n*2\r\n$1\r\na\r\n$1\r\n5\r\n", "XRANGE", "teng:113:s", "-", "+");
            c.Reply(":0\r\n", "XTRIM", "teng:113:s", "MAXLEN", "=", "10");
            c.Reply(":2\r\n", "XTRIM", "teng:113:s", "MAXLEN", "0");
            c.Reply(":0\r\n", "XLEN", "teng:113:s");
            c.Reply(":1\r\n", "EXISTS", "teng:113:s");
            c.Reply(":0\r\n", "XTRIM", "teng:113:missing", "MAXLEN", "1");
            c.Reply("-ERR The MAXLEN argument must be >= 0.\r\n", "XTRIM", "teng:113:s", "MAXLEN", "-1");
            c.Reply("-ERR syntax error\r\n", "XTRIM", "teng:113:s", "BAD", "1");
            c.Reply("+OK\r\n", "SET", "teng:113:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XTRIM", "teng:113:str", "MAXLEN", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-114", "StreamLengthAsync", "XLEN counts entries, 0 when missing");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:114:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:114:s", "2-0", "a", "2");
            c.Reply(":2\r\n", "XLEN", "teng:114:s");
            c.Reply(":1\r\n", "XDEL", "teng:114:s", "1-0");
            c.Reply(":1\r\n", "XLEN", "teng:114:s");
            c.Reply(":0\r\n", "XLEN", "teng:114:missing");
            c.Reply("+OK\r\n", "SET", "teng:114:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XLEN", "teng:114:str");
            cases.Add(c);

            c = new EngineCase("T-ENG-115", "StreamRangeAsync", "XRANGE and XREVRANGE read inclusive, exclusive, and incomplete id ranges with COUNT");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:115:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:115:s", "2-0", "a", "2");
            c.Reply("$3\r\n2-1\r\n", "XADD", "teng:115:s", "2-1", "a", "3");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:115:s", "3-0", "a", "4");
            c.Reply("*4\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n2-1\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n4\r\n", "XRANGE", "teng:115:s", "-", "+");
            c.Reply("*2\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n2-1\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XRANGE", "teng:115:s", "2", "2");
            c.Reply("*2\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n2-1\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XRANGE", "teng:115:s", "(1-0", "+", "COUNT", "2");
            c.Reply("*2\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n4\r\n*2\r\n$3\r\n2-1\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XREVRANGE", "teng:115:s", "+", "-", "COUNT", "2");
            c.Reply("*2\r\n*2\r\n$3\r\n2-1\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREVRANGE", "teng:115:s", "(3-0", "2");
            c.Reply("_\r\n", "XRANGE", "teng:115:s", "-", "+", "COUNT", "0");
            c.Reply("*0\r\n", "XRANGE", "teng:115:s", "3", "2");
            c.Reply("*0\r\n", "XRANGE", "teng:115:missing", "-", "+");
            c.Reply("-ERR Invalid stream ID specified as stream command argument\r\n", "XRANGE", "teng:115:s", "x", "+");
            c.Reply("-ERR invalid start ID for the interval\r\n", "XRANGE", "teng:115:s", "(18446744073709551615-18446744073709551615", "+");
            c.Reply("+OK\r\n", "SET", "teng:115:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XRANGE", "teng:115:str", "-", "+");
            cases.Add(c);

            c = new EngineCase("T-ENG-116", "StreamDeleteAsync", "XDEL counts deleted entries and keeps the stream");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:116:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:116:s", "2-0", "a", "2");
            c.Reply(":1\r\n", "XDEL", "teng:116:s", "1-0", "9-0", "1-0");
            c.Reply(":1\r\n", "XLEN", "teng:116:s");
            c.Reply(":1\r\n", "XDEL", "teng:116:s", "2-0");
            c.Reply(":1\r\n", "EXISTS", "teng:116:s");
            c.Reply(":0\r\n", "XDEL", "teng:116:missing", "1-0");
            c.Reply("-ERR Invalid stream ID specified as stream command argument\r\n", "XDEL", "teng:116:s", "bad");
            c.Reply("+OK\r\n", "SET", "teng:116:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XDEL", "teng:116:str", "1-0");
            cases.Add(c);

            c = new EngineCase("T-ENG-117", "StreamDeleteExAsync", "XDELEX returns per-id codes under KEEPREF, DELREF, and ACKED");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:117:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:117:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:117:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:117:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:117:s\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "2", "STREAMS", "teng:117:s", ">");
            c.Reply("*2\r\n:1\r\n:-1\r\n", "XDELEX", "teng:117:s", "IDS", "2", "1-0", "9-0");
            c.Reply("*2\r\n:2\r\n:2\r\n", "XDELEX", "teng:117:s", "ACKED", "IDS", "2", "2-0", "3-0");
            c.Reply("*4\r\n:2\r\n$3\r\n1-0\r\n$3\r\n2-0\r\n*1\r\n*2\r\n$1\r\nc\r\n$1\r\n2\r\n", "XPENDING", "teng:117:s", "g");
            c.Reply("*1\r\n:1\r\n", "XDELEX", "teng:117:s", "DELREF", "IDS", "1", "2-0");
            c.Reply("*4\r\n:1\r\n$3\r\n1-0\r\n$3\r\n1-0\r\n*1\r\n*2\r\n$1\r\nc\r\n$1\r\n1\r\n", "XPENDING", "teng:117:s", "g");
            c.Reply("*1\r\n:-1\r\n", "XDELEX", "teng:117:missing", "IDS", "1", "1-0");
            c.Reply("-ERR The `numids` parameter must match the number of arguments\r\n", "XDELEX", "teng:117:s", "IDS", "2", "1-0");
            c.Reply("-ERR wrong number of arguments for 'xdelex' command\r\n", "XDELEX", "teng:117:s", "IDS", "0");
            c.Reply("+OK\r\n", "SET", "teng:117:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XDELEX", "teng:117:str", "IDS", "1", "1-0");
            cases.Add(c);

            c = new EngineCase("T-ENG-118", "StreamSetIdAsync", "XSETID sets the last id, entries added, and max deleted id, and refuses an id below the top");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:118:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:118:s", "2-0", "a", "2");
            c.Reply("+OK\r\n", "XSETID", "teng:118:s", "5-0");
            c.Reply("-ERR The ID specified in XADD is equal or smaller than the target stream top item\r\n", "XADD", "teng:118:s", "3-0", "a", "3");
            c.Reply("$3\r\n5-1\r\n", "XADD", "teng:118:s", "5-*", "a", "3");
            c.Reply("-ERR The ID specified in XSETID is smaller than the target stream top item\r\n", "XSETID", "teng:118:s", "1-0");
            c.Reply("+OK\r\n", "XSETID", "teng:118:s", "9-0", "ENTRIESADDED", "10", "MAXDELETEDID", "3-0");
            c.Reply("-ERR The entries_added specified in XSETID is smaller than the target stream length\r\n", "XSETID", "teng:118:s", "10-0", "ENTRIESADDED", "1");
            c.Reply("-ERR The ID specified in XSETID is smaller than the provided max_deleted_entry_id\r\n", "XSETID", "teng:118:s", "10-0", "ENTRIESADDED", "20", "MAXDELETEDID", "11-0");
            c.Reply("-ERR no such key\r\n", "XSETID", "teng:118:missing", "1-0");
            c.Reply("-ERR Invalid stream ID specified as stream command argument\r\n", "XSETID", "teng:118:s", "bad");
            c.Reply("+OK\r\n", "SET", "teng:118:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XSETID", "teng:118:str", "1-0");
            cases.Add(c);

            c = new EngineCase("T-ENG-119", "StreamReadAsync", "XREAD reads after each position, with COUNT, $ and +, as a map keyed by stream, and nil when nothing is new");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:119:a", "1-0", "x", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:119:a", "2-0", "x", "2");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:119:b", "1-0", "y", "1");
            c.Reply("%2\r\n$10\r\nteng:119:a\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\nx\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\nx\r\n$1\r\n2\r\n$10\r\nteng:119:b\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\ny\r\n$1\r\n1\r\n", "XREAD", "STREAMS", "teng:119:a", "teng:119:b", "0", "0");
            c.Reply("%1\r\n$10\r\nteng:119:a\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\nx\r\n$1\r\n1\r\n", "XREAD", "COUNT", "1", "STREAMS", "teng:119:a", "teng:119:b", "0", "1-0");
            c.Reply("_\r\n", "XREAD", "STREAMS", "teng:119:a", "2-0");
            c.Reply("_\r\n", "XREAD", "STREAMS", "teng:119:a", "$");
            c.Reply("%1\r\n$10\r\nteng:119:a\r\n*1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\nx\r\n$1\r\n2\r\n", "XREAD", "STREAMS", "teng:119:a", "+");
            c.Reply("_\r\n", "XREAD", "STREAMS", "teng:119:missing", "0");
            c.Reply("%1\r\n$10\r\nteng:119:a\r\n*1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\nx\r\n$1\r\n2\r\n", "XREAD", "BLOCK", "0", "STREAMS", "teng:119:a", "1");
            c.Reply("-ERR wrong number of arguments for 'xread' command\r\n", "XREAD", "STREAMS", "teng:119:a");
            c.Reply("-ERR Invalid stream ID specified as stream command argument\r\n", "XREAD", "STREAMS", "teng:119:a", "bad");
            c.Reply("+OK\r\n", "SET", "teng:119:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XREAD", "STREAMS", "teng:119:str", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-120", "StreamGroupCreateAsync", "XGROUP CREATE needs the key or MKSTREAM, refuses a duplicate group, and sets the start id and ENTRIESREAD");
            c.Reply("-ERR The XGROUP subcommand requires the key to exist. Note that for CREATE you may want to use the MKSTREAM option to create an empty stream automatically.\r\n", "XGROUP", "CREATE", "teng:120:s", "g", "$");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:120:s", "g", "$", "MKSTREAM");
            c.Reply("-BUSYGROUP Consumer Group name already exists\r\n", "XGROUP", "CREATE", "teng:120:s", "g", "0");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:120:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:120:s", "2-0", "a", "2");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:120:s", "g2", "0", "ENTRIESREAD", "1");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:120:s", "g3", "1-0");
            c.Reply("*3\r\n%6\r\n$4\r\nname\r\n$1\r\ng\r\n$9\r\nconsumers\r\n:0\r\n$7\r\npending\r\n:0\r\n$17\r\nlast-delivered-id\r\n$3\r\n0-0\r\n$12\r\nentries-read\r\n_\r\n$3\r\nlag\r\n:2\r\n%6\r\n$4\r\nname\r\n$2\r\ng2\r\n$9\r\nconsumers\r\n:0\r\n$7\r\npending\r\n:0\r\n$17\r\nlast-delivered-id\r\n$3\r\n0-0\r\n$12\r\nentries-read\r\n:1\r\n$3\r\nlag\r\n:2\r\n%6\r\n$4\r\nname\r\n$2\r\ng3\r\n$9\r\nconsumers\r\n:0\r\n$7\r\npending\r\n:0\r\n$17\r\nlast-delivered-id\r\n$3\r\n1-0\r\n$12\r\nentries-read\r\n_\r\n$3\r\nlag\r\n:1\r\n", "XINFO", "GROUPS", "teng:120:s");
            c.Reply("-ERR Invalid stream ID specified as stream command argument\r\n", "XGROUP", "CREATE", "teng:120:s", "g4", "bad");
            c.Reply("+OK\r\n", "SET", "teng:120:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XGROUP", "CREATE", "teng:120:str", "g", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-121", "StreamGroupSetIdAsync", "XGROUP SETID moves the last delivered id and ENTRIESREAD, and refuses a missing group");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:121:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:121:s", "2-0", "a", "2");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:121:s", "g", "$");
            c.Reply("_\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:121:s", ">");
            c.Reply("+OK\r\n", "XGROUP", "SETID", "teng:121:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:121:s\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "teng:121:s", ">");
            c.Reply("+OK\r\n", "XGROUP", "SETID", "teng:121:s", "g", "1-0", "ENTRIESREAD", "1");
            c.Reply("*1\r\n%6\r\n$4\r\nname\r\n$1\r\ng\r\n$9\r\nconsumers\r\n:1\r\n$7\r\npending\r\n:1\r\n$17\r\nlast-delivered-id\r\n$3\r\n1-0\r\n$12\r\nentries-read\r\n:1\r\n$3\r\nlag\r\n:1\r\n", "XINFO", "GROUPS", "teng:121:s");
            c.Reply("+OK\r\n", "XGROUP", "SETID", "teng:121:s", "g", "$");
            c.Reply("*1\r\n%6\r\n$4\r\nname\r\n$1\r\ng\r\n$9\r\nconsumers\r\n:1\r\n$7\r\npending\r\n:1\r\n$17\r\nlast-delivered-id\r\n$3\r\n2-0\r\n$12\r\nentries-read\r\n_\r\n$3\r\nlag\r\n:0\r\n", "XINFO", "GROUPS", "teng:121:s");
            c.Reply("-NOGROUP No such consumer group 'nog' for key name 'teng:121:s'\r\n", "XGROUP", "SETID", "teng:121:s", "nog", "0");
            c.Reply("-ERR The XGROUP subcommand requires the key to exist. Note that for CREATE you may want to use the MKSTREAM option to create an empty stream automatically.\r\n", "XGROUP", "SETID", "teng:121:missing", "g", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-122", "StreamGroupDestroyAsync", "XGROUP DESTROY returns 1 then 0 and needs the key");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:122:s", "1-0", "a", "1");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:122:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:122:s\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:122:s", ">");
            c.Reply(":1\r\n", "XGROUP", "DESTROY", "teng:122:s", "g");
            c.Reply(":0\r\n", "XGROUP", "DESTROY", "teng:122:s", "g");
            c.Reply("*0\r\n", "XINFO", "GROUPS", "teng:122:s");
            c.Reply("-ERR The XGROUP subcommand requires the key to exist. Note that for CREATE you may want to use the MKSTREAM option to create an empty stream automatically.\r\n", "XGROUP", "DESTROY", "teng:122:missing", "g");
            cases.Add(c);

            c = new EngineCase("T-ENG-123", "StreamConsumerCreateAsync", "XGROUP CREATECONSUMER returns 1 then 0 and needs the group");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:123:s", "1-0", "a", "1");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:123:s", "g", "0");
            c.Reply(":1\r\n", "XGROUP", "CREATECONSUMER", "teng:123:s", "g", "c");
            c.Reply(":0\r\n", "XGROUP", "CREATECONSUMER", "teng:123:s", "g", "c");
            c.Reply("-NOGROUP No such consumer group 'nog' for key name 'teng:123:s'\r\n", "XGROUP", "CREATECONSUMER", "teng:123:s", "nog", "c");
            c.Reply("-ERR The XGROUP subcommand requires the key to exist. Note that for CREATE you may want to use the MKSTREAM option to create an empty stream automatically.\r\n", "XGROUP", "CREATECONSUMER", "teng:123:missing", "g", "c");
            c.Reply("*1\r\n%6\r\n$4\r\nname\r\n$1\r\ng\r\n$9\r\nconsumers\r\n:1\r\n$7\r\npending\r\n:0\r\n$17\r\nlast-delivered-id\r\n$3\r\n0-0\r\n$12\r\nentries-read\r\n_\r\n$3\r\nlag\r\n:1\r\n", "XINFO", "GROUPS", "teng:123:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-124", "StreamConsumerDeleteAsync", "XGROUP DELCONSUMER returns the consumer's pending count and drops its entries");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:124:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:124:s", "2-0", "a", "2");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:124:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:124:s\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:124:s", ">");
            c.Reply(":2\r\n", "XGROUP", "DELCONSUMER", "teng:124:s", "g", "c");
            c.Reply(":0\r\n", "XGROUP", "DELCONSUMER", "teng:124:s", "g", "c");
            c.Reply("*4\r\n:0\r\n_\r\n_\r\n_\r\n", "XPENDING", "teng:124:s", "g");
            c.Reply("-NOGROUP No such consumer group 'nog' for key name 'teng:124:s'\r\n", "XGROUP", "DELCONSUMER", "teng:124:s", "nog", "c");
            c.Reply("*1\r\n%6\r\n$4\r\nname\r\n$1\r\ng\r\n$9\r\nconsumers\r\n:0\r\n$7\r\npending\r\n:0\r\n$17\r\nlast-delivered-id\r\n$3\r\n2-0\r\n$12\r\nentries-read\r\n:2\r\n$3\r\nlag\r\n:0\r\n", "XINFO", "GROUPS", "teng:124:s");
            cases.Add(c);

            c = new EngineCase("T-ENG-125", "StreamReadGroupAsync", "XREADGROUP delivers new entries, replays history, honours COUNT and NOACK, and refuses a missing group");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:125:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:125:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:125:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:125:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:125:s\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "teng:125:s", ">");
            c.Reply("%1\r\n$10\r\nteng:125:s\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:125:s", "0");
            c.Reply("%1\r\n$10\r\nteng:125:s\r\n*1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c2", "COUNT", "1", "STREAMS", "teng:125:s", ">");
            c.Reply("%1\r\n$10\r\nteng:125:s\r\n*1\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XREADGROUP", "GROUP", "g", "c", "NOACK", "STREAMS", "teng:125:s", ">");
            c.Reply("_\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:125:s", ">");
            c.Reply("%1\r\n$10\r\nteng:125:s\r\n*1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c2", "STREAMS", "teng:125:s", "0");
            c.Reply("*4\r\n:2\r\n$3\r\n1-0\r\n$3\r\n2-0\r\n*2\r\n*2\r\n$1\r\nc\r\n$1\r\n1\r\n*2\r\n$2\r\nc2\r\n$1\r\n1\r\n", "XPENDING", "teng:125:s", "g");
            c.Reply(":1\r\n", "XACK", "teng:125:s", "g", "1-0");
            c.Reply("%1\r\n$10\r\nteng:125:s\r\n*0\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:125:s", "0");
            c.Reply("-NOGROUP No such key 'teng:125:s' or consumer group 'nog' in XREADGROUP with GROUP option\r\n", "XREADGROUP", "GROUP", "nog", "c", "STREAMS", "teng:125:s", ">");
            c.Reply("-NOGROUP No such key 'teng:125:missing' or consumer group 'g' in XREADGROUP with GROUP option\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:125:missing", ">");
            c.Reply("-ERR The + ID is meaningless in the context of XREADGROUP: you want to read the history of this consumer by specifying a proper ID, or use the > ID to get new messages. The + ID would just return an empty result set.\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:125:s", "+");
            cases.Add(c);

            c = new EngineCase("T-ENG-126", "StreamAcknowledgeAsync", "XACK counts acknowledged entries, 0 for a missing key or group");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:126:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:126:s", "2-0", "a", "2");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:126:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:126:s\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:126:s", ">");
            c.Reply(":1\r\n", "XACK", "teng:126:s", "g", "1-0", "9-0", "1-0");
            c.Reply(":0\r\n", "XACK", "teng:126:s", "g", "1-0");
            c.Reply(":0\r\n", "XACK", "teng:126:s", "nog", "2-0");
            c.Reply(":0\r\n", "XACK", "teng:126:missing", "g", "1-0");
            c.Reply("*4\r\n:1\r\n$3\r\n2-0\r\n$3\r\n2-0\r\n*1\r\n*2\r\n$1\r\nc\r\n$1\r\n1\r\n", "XPENDING", "teng:126:s", "g");
            c.Reply("-ERR Invalid stream ID specified as stream command argument\r\n", "XACK", "teng:126:s", "g", "bad");
            c.Reply("+OK\r\n", "SET", "teng:126:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XACK", "teng:126:str", "g", "1-0");
            cases.Add(c);

            c = new EngineCase("T-ENG-127", "StreamAcknowledgeDeleteAsync", "XACKDEL acknowledges and deletes with per-id codes under KEEPREF, DELREF, and ACKED");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:127:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:127:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:127:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:127:s", "g", "0");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:127:s", "h", "0");
            c.Reply("%1\r\n$10\r\nteng:127:s\r\n*3\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:127:s", ">");
            c.Reply("%1\r\n$10\r\nteng:127:s\r\n*3\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XREADGROUP", "GROUP", "h", "c", "STREAMS", "teng:127:s", ">");
            c.Reply("*2\r\n:1\r\n:-1\r\n", "XACKDEL", "teng:127:s", "g", "IDS", "2", "1-0", "9-0");
            c.Reply("*4\r\n:3\r\n$3\r\n1-0\r\n$3\r\n3-0\r\n*1\r\n*2\r\n$1\r\nc\r\n$1\r\n3\r\n", "XPENDING", "teng:127:s", "h");
            c.Reply("*1\r\n:2\r\n", "XACKDEL", "teng:127:s", "g", "ACKED", "IDS", "1", "2-0");
            c.Reply(":2\r\n", "XLEN", "teng:127:s");
            c.Reply("*1\r\n:1\r\n", "XACKDEL", "teng:127:s", "g", "DELREF", "IDS", "1", "3-0");
            c.Reply("*4\r\n:2\r\n$3\r\n1-0\r\n$3\r\n2-0\r\n*1\r\n*2\r\n$1\r\nc\r\n$1\r\n2\r\n", "XPENDING", "teng:127:s", "h");
            c.Reply("*1\r\n:-1\r\n", "XACKDEL", "teng:127:s", "nog", "IDS", "1", "1-0");
            c.Reply("*1\r\n:-1\r\n", "XACKDEL", "teng:127:missing", "g", "IDS", "1", "1-0");
            c.Reply("-ERR The `numids` parameter must match the number of arguments\r\n", "XACKDEL", "teng:127:s", "g", "IDS", "2", "1-0");
            cases.Add(c);

            c = new EngineCase("T-ENG-128", "StreamNegativeAcknowledgeAsync", "XNACK releases pending entries in SILENT, FAIL, and FATAL modes with RETRYCOUNT");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:128:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:128:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:128:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:128:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:128:s\r\n*3\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:128:s", ">");
            c.Reply(":1\r\n", "XNACK", "teng:128:s", "g", "SILENT", "IDS", "1", "1-0");
            c.Reply("*4\r\n:3\r\n$3\r\n1-0\r\n$3\r\n3-0\r\n*1\r\n*2\r\n$1\r\nc\r\n$1\r\n2\r\n", "XPENDING", "teng:128:s", "g");
            c.Reply(":1\r\n", "XNACK", "teng:128:s", "g", "FAIL", "IDS", "2", "2-0", "9-0");
            c.Reply(":1\r\n", "XNACK", "teng:128:s", "g", "FATAL", "IDS", "1", "3-0", "RETRYCOUNT", "7");
            c.Reply("*3\r\n*4\r\n$3\r\n1-0\r\n$0\r\n\r\n:-1\r\n:0\r\n*4\r\n$3\r\n2-0\r\n$0\r\n\r\n:-1\r\n:1\r\n*4\r\n$3\r\n3-0\r\n$0\r\n\r\n:-1\r\n:7\r\n", "XPENDING", "teng:128:s", "g", "-", "+", "10");
            c.Reply("_\r\n", "XREADGROUP", "GROUP", "g", "c2", "STREAMS", "teng:128:s", ">");
            c.Reply("-NOGROUP No such key 'teng:128:s' or consumer group 'nog'\r\n", "XNACK", "teng:128:s", "nog", "SILENT", "IDS", "1", "1-0");
            c.Reply("-ERR mode must be SILENT, FAIL, or FATAL\r\n", "XNACK", "teng:128:s", "g", "BAD", "IDS", "1", "1-0");
            c.Reply("-NOGROUP No such key 'teng:128:missing' or consumer group 'g'\r\n", "XNACK", "teng:128:missing", "g", "SILENT", "IDS", "1", "1-0");
            cases.Add(c);

            c = new EngineCase("T-ENG-129", "StreamPendingSummaryAsync", "XPENDING summarises the pending count, id bounds, and per-consumer counts");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:129:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:129:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:129:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:129:s", "g", "0");
            c.Reply("*4\r\n:0\r\n_\r\n_\r\n_\r\n", "XPENDING", "teng:129:s", "g");
            c.Reply("%1\r\n$10\r\nteng:129:s\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "2", "STREAMS", "teng:129:s", ">");
            c.Reply("%1\r\n$10\r\nteng:129:s\r\n*1\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XREADGROUP", "GROUP", "g", "d", "STREAMS", "teng:129:s", ">");
            c.Reply("*4\r\n:3\r\n$3\r\n1-0\r\n$3\r\n3-0\r\n*2\r\n*2\r\n$1\r\nc\r\n$1\r\n2\r\n*2\r\n$1\r\nd\r\n$1\r\n1\r\n", "XPENDING", "teng:129:s", "g");
            c.Reply(":1\r\n", "XACK", "teng:129:s", "g", "1-0");
            c.Reply("*4\r\n:2\r\n$3\r\n2-0\r\n$3\r\n3-0\r\n*2\r\n*2\r\n$1\r\nc\r\n$1\r\n1\r\n*2\r\n$1\r\nd\r\n$1\r\n1\r\n", "XPENDING", "teng:129:s", "g");
            c.Reply("-NOGROUP No such key 'teng:129:s' or consumer group 'nog'\r\n", "XPENDING", "teng:129:s", "nog");
            c.Reply("-NOGROUP No such key 'teng:129:missing' or consumer group 'g'\r\n", "XPENDING", "teng:129:missing", "g");
            cases.Add(c);

            c = new EngineCase("T-ENG-130", "StreamPendingRangeAsync", "XPENDING with a range lists entries per consumer with delivery counts and filters by IDLE");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:130:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:130:s", "2-0", "a", "2");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:130:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:130:s\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "teng:130:s", ">");
            c.Reply("%1\r\n$10\r\nteng:130:s\r\n*1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "d", "STREAMS", "teng:130:s", ">");
            c.Pattern("\\*2\\r\\n\\*4\\r\\n\\$3\\r\\n1-0\\r\\n\\$1\\r\\nc\\r\\n:\\d+\\r\\n:1\\r\\n\\*4\\r\\n\\$3\\r\\n2-0\\r\\n\\$1\\r\\nd\\r\\n:\\d+\\r\\n:1\\r\\n", "XPENDING", "teng:130:s", "g", "-", "+", "10");
            c.Pattern("\\*1\\r\\n\\*4\\r\\n\\$3\\r\\n2-0\\r\\n\\$1\\r\\nd\\r\\n:\\d+\\r\\n:1\\r\\n", "XPENDING", "teng:130:s", "g", "-", "+", "10", "d");
            c.Reply("*0\r\n", "XPENDING", "teng:130:s", "g", "-", "+", "10", "nobody");
            c.Reply("*0\r\n", "XPENDING", "teng:130:s", "g", "IDLE", "100000000", "-", "+", "10");
            c.Reply("*0\r\n", "XPENDING", "teng:130:s", "g", "(1-0", "+", "0");
            c.Reply("*0\r\n", "XPENDING", "teng:130:s", "g", "-", "+", "-1");
            c.Reply("-NOGROUP No such key 'teng:130:s' or consumer group 'nog'\r\n", "XPENDING", "teng:130:s", "nog", "-", "+", "10");
            cases.Add(c);

            c = new EngineCase("T-ENG-131", "StreamClaimAsync", "XCLAIM moves pending entries to a consumer, with JUSTID, RETRYCOUNT, and FORCE, and skips unknown ids");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:131:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:131:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:131:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:131:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:131:s\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "2", "STREAMS", "teng:131:s", ">");
            c.Reply("*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "XCLAIM", "teng:131:s", "g", "d", "0", "1-0", "9-0");
            c.Reply("*1\r\n$3\r\n2-0\r\n", "XCLAIM", "teng:131:s", "g", "d", "0", "2-0", "JUSTID");
            c.Reply("*4\r\n:2\r\n$3\r\n1-0\r\n$3\r\n2-0\r\n*1\r\n*2\r\n$1\r\nd\r\n$1\r\n2\r\n", "XPENDING", "teng:131:s", "g");
            c.Reply("*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n", "XCLAIM", "teng:131:s", "g", "d", "0", "1-0", "RETRYCOUNT", "5");
            c.Pattern("\\*1\\r\\n\\*4\\r\\n\\$3\\r\\n1-0\\r\\n\\$1\\r\\nd\\r\\n:\\d+\\r\\n:5\\r\\n", "XPENDING", "teng:131:s", "g", "-", "+", "1");
            c.Reply("*0\r\n", "XCLAIM", "teng:131:s", "g", "d", "0", "3-0");
            c.Reply("*1\r\n$3\r\n3-0\r\n", "XCLAIM", "teng:131:s", "g", "d", "0", "3-0", "FORCE", "JUSTID");
            c.Reply("*4\r\n:3\r\n$3\r\n1-0\r\n$3\r\n3-0\r\n*1\r\n*2\r\n$1\r\nd\r\n$1\r\n3\r\n", "XPENDING", "teng:131:s", "g");
            c.Reply("*0\r\n", "XCLAIM", "teng:131:s", "g", "d", "100000000", "1-0");
            c.Reply("-NOGROUP No such key 'teng:131:s' or consumer group 'nog'\r\n", "XCLAIM", "teng:131:s", "nog", "d", "0", "1-0");
            c.Reply("-ERR Invalid min-idle-time argument for XCLAIM\r\n", "XCLAIM", "teng:131:s", "g", "d", "x", "1-0");
            cases.Add(c);

            c = new EngineCase("T-ENG-132", "StreamAutoClaimAsync", "XAUTOCLAIM claims idle entries from a start id, returns the next cursor, and reports deleted ids");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:132:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:132:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:132:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:132:s", "g", "0");
            c.Reply("%1\r\n$10\r\nteng:132:s\r\n*3\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n", "XREADGROUP", "GROUP", "g", "c", "STREAMS", "teng:132:s", ">");
            c.Reply("*3\r\n$3\r\n2-0\r\n*1\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*0\r\n", "XAUTOCLAIM", "teng:132:s", "g", "d", "0", "0-0", "COUNT", "1");
            c.Reply("*3\r\n$3\r\n0-0\r\n*2\r\n$3\r\n2-0\r\n$3\r\n3-0\r\n*0\r\n", "XAUTOCLAIM", "teng:132:s", "g", "d", "0", "2-0", "COUNT", "10", "JUSTID");
            c.Reply(":1\r\n", "XDEL", "teng:132:s", "1-0");
            c.Reply("*3\r\n$3\r\n0-0\r\n*2\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n*2\r\n$3\r\n3-0\r\n*2\r\n$1\r\na\r\n$1\r\n3\r\n*1\r\n$3\r\n1-0\r\n", "XAUTOCLAIM", "teng:132:s", "g", "e", "0", "0");
            c.Reply("*4\r\n:2\r\n$3\r\n2-0\r\n$3\r\n3-0\r\n*1\r\n*2\r\n$1\r\ne\r\n$1\r\n2\r\n", "XPENDING", "teng:132:s", "g");
            c.Reply("*3\r\n$3\r\n0-0\r\n*0\r\n*0\r\n", "XAUTOCLAIM", "teng:132:s", "g", "e", "100000000", "0");
            c.Reply("-NOGROUP No such key 'teng:132:s' or consumer group 'nog'\r\n", "XAUTOCLAIM", "teng:132:s", "nog", "e", "0", "0");
            c.Reply("-ERR COUNT must be > 0\r\n", "XAUTOCLAIM", "teng:132:s", "g", "e", "0", "0", "COUNT", "0");
            c.Reply("-NOGROUP No such key 'teng:132:missing' or consumer group 'g'\r\n", "XAUTOCLAIM", "teng:132:missing", "g", "e", "0", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-133", "StreamInfoAsync", "XINFO STREAM reports length, ids, counters, groups, first and last entries, and FULL detail");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:133:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:133:s", "2-0", "b", "2");
            c.Reply(":1\r\n", "XDEL", "teng:133:s", "1-0");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:133:s", "3-0", "c", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:133:s", "g", "0");
            c.Pattern("%16\\r\\n\\$6\\r\\nlength\\r\\n:2\\r\\n\\$15\\r\\nradix-tree-keys\\r\\n:\\d+\\r\\n\\$16\\r\\nradix-tree-nodes\\r\\n:\\d+\\r\\n\\$17\\r\\nlast-generated-id\\r\\n\\$3\\r\\n3-0\\r\\n\\$20\\r\\nmax-deleted-entry-id\\r\\n\\$3\\r\\n1-0\\r\\n\\$13\\r\\nentries-added\\r\\n:3\\r\\n\\$23\\r\\nrecorded-first-entry-id\\r\\n\\$3\\r\\n2-0\\r\\n\\$13\\r\\nidmp-duration\\r\\n:100\\r\\n\\$12\\r\\nidmp-maxsize\\r\\n:100\\r\\n\\$12\\r\\npids-tracked\\r\\n:0\\r\\n\\$12\\r\\niids-tracked\\r\\n:0\\r\\n\\$10\\r\\niids-added\\r\\n:0\\r\\n\\$15\\r\\niids-duplicates\\r\\n:0\\r\\n\\$6\\r\\ngroups\\r\\n:1\\r\\n\\$11\\r\\nfirst-entry\\r\\n\\*2\\r\\n\\$3\\r\\n2-0\\r\\n\\*2\\r\\n\\$1\\r\\nb\\r\\n\\$1\\r\\n2\\r\\n\\$10\\r\\nlast-entry\\r\\n\\*2\\r\\n\\$3\\r\\n3-0\\r\\n\\*2\\r\\n\\$1\\r\\nc\\r\\n\\$1\\r\\n3\\r\\n", "XINFO", "STREAM", "teng:133:s");
            c.Pattern("%15\\r\\n.*\\$7\\r\\nentries\\r\\n\\*1\\r\\n\\*2\\r\\n\\$3\\r\\n2-0\\r\\n\\*2\\r\\n\\$1\\r\\nb\\r\\n\\$1\\r\\n2\\r\\n\\$6\\r\\ngroups\\r\\n\\*1\\r\\n%8\\r\\n\\$4\\r\\nname\\r\\n\\$1\\r\\ng\\r\\n.*", "XINFO", "STREAM", "teng:133:s", "FULL", "COUNT", "1");
            c.Reply("-ERR no such key\r\n", "XINFO", "STREAM", "teng:133:missing");
            c.Reply("-ERR unknown subcommand or wrong number of arguments for 'STREAM'. Try XINFO HELP.\r\n", "XINFO", "STREAM", "teng:133:s", "BAD");
            c.Reply("+OK\r\n", "SET", "teng:133:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XINFO", "STREAM", "teng:133:str");
            cases.Add(c);

            c = new EngineCase("T-ENG-134", "StreamGroupInfoAsync", "XINFO GROUPS reports consumers, pending, last delivered id, entries read, and lag per group");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:134:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:134:s", "2-0", "a", "2");
            c.Reply("$3\r\n3-0\r\n", "XADD", "teng:134:s", "3-0", "a", "3");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:134:s", "g", "0");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:134:s", "h", "$");
            c.Reply("%1\r\n$10\r\nteng:134:s\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "2", "STREAMS", "teng:134:s", ">");
            c.Reply("*2\r\n%6\r\n$4\r\nname\r\n$1\r\ng\r\n$9\r\nconsumers\r\n:1\r\n$7\r\npending\r\n:2\r\n$17\r\nlast-delivered-id\r\n$3\r\n2-0\r\n$12\r\nentries-read\r\n:2\r\n$3\r\nlag\r\n:1\r\n%6\r\n$4\r\nname\r\n$1\r\nh\r\n$9\r\nconsumers\r\n:0\r\n$7\r\npending\r\n:0\r\n$17\r\nlast-delivered-id\r\n$3\r\n3-0\r\n$12\r\nentries-read\r\n_\r\n$3\r\nlag\r\n:0\r\n", "XINFO", "GROUPS", "teng:134:s");
            c.Reply(":1\r\n", "XDEL", "teng:134:s", "3-0");
            c.Reply("*2\r\n%6\r\n$4\r\nname\r\n$1\r\ng\r\n$9\r\nconsumers\r\n:1\r\n$7\r\npending\r\n:2\r\n$17\r\nlast-delivered-id\r\n$3\r\n2-0\r\n$12\r\nentries-read\r\n:2\r\n$3\r\nlag\r\n_\r\n%6\r\n$4\r\nname\r\n$1\r\nh\r\n$9\r\nconsumers\r\n:0\r\n$7\r\npending\r\n:0\r\n$17\r\nlast-delivered-id\r\n$3\r\n3-0\r\n$12\r\nentries-read\r\n_\r\n$3\r\nlag\r\n:0\r\n", "XINFO", "GROUPS", "teng:134:s");
            c.Reply("-ERR no such key\r\n", "XINFO", "GROUPS", "teng:134:missing");
            c.Reply("+OK\r\n", "SET", "teng:134:str", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "XINFO", "GROUPS", "teng:134:str");
            cases.Add(c);

            c = new EngineCase("T-ENG-135", "StreamConsumerInfoAsync", "XINFO CONSUMERS reports each consumer's pending count, idle, and inactive times");
            c.Reply("$3\r\n1-0\r\n", "XADD", "teng:135:s", "1-0", "a", "1");
            c.Reply("$3\r\n2-0\r\n", "XADD", "teng:135:s", "2-0", "a", "2");
            c.Reply("+OK\r\n", "XGROUP", "CREATE", "teng:135:s", "g", "0");
            c.Reply(":1\r\n", "XGROUP", "CREATECONSUMER", "teng:135:s", "g", "idler");
            c.Reply("%1\r\n$10\r\nteng:135:s\r\n*2\r\n*2\r\n$3\r\n1-0\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n*2\r\n$3\r\n2-0\r\n*2\r\n$1\r\na\r\n$1\r\n2\r\n", "XREADGROUP", "GROUP", "g", "c", "COUNT", "2", "STREAMS", "teng:135:s", ">");
            c.Pattern("\\*2\\r\\n%4\\r\\n\\$4\\r\\nname\\r\\n\\$1\\r\\nc\\r\\n\\$7\\r\\npending\\r\\n:2\\r\\n\\$4\\r\\nidle\\r\\n:\\d+\\r\\n\\$8\\r\\ninactive\\r\\n:\\d+\\r\\n%4\\r\\n\\$4\\r\\nname\\r\\n\\$5\\r\\nidler\\r\\n\\$7\\r\\npending\\r\\n:0\\r\\n\\$4\\r\\nidle\\r\\n:\\d+\\r\\n\\$8\\r\\ninactive\\r\\n:-1\\r\\n", "XINFO", "CONSUMERS", "teng:135:s", "g");
            c.Reply("-NOGROUP No such consumer group 'nog' for key name 'teng:135:s'\r\n", "XINFO", "CONSUMERS", "teng:135:s", "nog");
            c.Reply("-ERR no such key\r\n", "XINFO", "CONSUMERS", "teng:135:missing", "g");
            cases.Add(c);
        }
    }
}
