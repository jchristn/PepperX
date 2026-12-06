namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.KeySpace.IKeyEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class KeyEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-027", "KeyDeleteAsync", "DEL and UNLINK delete keys of every type and count each key once");
            c.Reply("+OK\r\n", "MSET", "teng:027:a", "1", "teng:027:b", "2");
            c.Reply(":1\r\n", "RPUSH", "teng:027:l", "x");
            c.Reply(":1\r\n", "SADD", "teng:027:s", "x");
            c.Reply(":3\r\n", "DEL", "teng:027:a", "teng:027:b", "teng:027:l", "teng:027:missing");
            c.Reply(":0\r\n", "DEL", "teng:027:a");
            c.Reply(":1\r\n", "UNLINK", "teng:027:s", "teng:027:s");
            c.Reply(":0\r\n", "EXISTS", "teng:027:a", "teng:027:b", "teng:027:l", "teng:027:s");
            c.Reply(":0\r\n", "DEL", "teng:027:a", "teng:027:a");
            cases.Add(c);

            c = new EngineCase("T-ENG-028", "KeyExistsAsync", "EXISTS counts every named key, duplicates included, and ignores expired keys");
            c.Reply("+OK\r\n", "SET", "teng:028:a", "1");
            c.Reply(":2\r\n", "EXISTS", "teng:028:a", "teng:028:a", "teng:028:missing");
            c.Reply(":0\r\n", "EXISTS", "teng:028:missing");
            c.Reply(":1\r\n", "SADD", "teng:028:s", "x");
            c.Reply(":2\r\n", "EXISTS", "teng:028:s", "teng:028:a");
            c.Reply("+OK\r\n", "SET", "teng:028:e", "1", "PXAT", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:028:e");
            cases.Add(c);

            c = new EngineCase("T-ENG-029", "KeyTouchAsync", "TOUCH counts existing keys, duplicates included");
            c.Reply("+OK\r\n", "SET", "teng:029:a", "1");
            c.Reply(":1\r\n", "RPUSH", "teng:029:l", "x");
            c.Reply(":3\r\n", "TOUCH", "teng:029:a", "teng:029:a", "teng:029:missing", "teng:029:l");
            c.Reply(":0\r\n", "TOUCH", "teng:029:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-030", "KeyTypeAsync", "TYPE names every type, string for HyperLogLogs, none when missing");
            c.Reply("+OK\r\n", "SET", "teng:030:s", "v");
            c.Reply(":1\r\n", "RPUSH", "teng:030:l", "x");
            c.Reply(":1\r\n", "SADD", "teng:030:t", "x");
            c.Reply(":1\r\n", "ZADD", "teng:030:z", "1", "x");
            c.Reply(":1\r\n", "HSET", "teng:030:h", "f", "v");
            c.Reply("$3\r\n1-1\r\n", "XADD", "teng:030:x", "1-1", "f", "v");
            c.Reply(":1\r\n", "PFADD", "teng:030:p", "x");
            c.Reply("+string\r\n", "TYPE", "teng:030:s");
            c.Reply("+list\r\n", "TYPE", "teng:030:l");
            c.Reply("+set\r\n", "TYPE", "teng:030:t");
            c.Reply("+zset\r\n", "TYPE", "teng:030:z");
            c.Reply("+hash\r\n", "TYPE", "teng:030:h");
            c.Reply("+stream\r\n", "TYPE", "teng:030:x");
            c.Reply("+string\r\n", "TYPE", "teng:030:p");
            c.Reply("+none\r\n", "TYPE", "teng:030:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-031", "KeyRenameAsync", "RENAME moves the value and its expiry, RENAMENX refuses an existing destination, renaming to itself succeeds");
            c.Reply("+OK\r\n", "SET", "teng:031:a", "1", "EXAT", "4102444800");
            c.Reply("+OK\r\n", "RENAME", "teng:031:a", "teng:031:b");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:031:b");
            c.Reply(":0\r\n", "EXISTS", "teng:031:a");
            c.Reply("-ERR no such key\r\n", "RENAME", "teng:031:missing", "teng:031:c");
            c.Reply("-ERR no such key\r\n", "RENAMENX", "teng:031:missing", "teng:031:c");
            c.Reply("+OK\r\n", "SET", "teng:031:c", "2");
            c.Reply(":0\r\n", "RENAMENX", "teng:031:b", "teng:031:c");
            c.Reply(":1\r\n", "RENAMENX", "teng:031:b", "teng:031:d");
            c.Reply("$1\r\n1\r\n", "GET", "teng:031:d");
            c.Reply("+OK\r\n", "RENAME", "teng:031:d", "teng:031:d");
            c.Reply(":0\r\n", "RENAMENX", "teng:031:d", "teng:031:d");
            c.Reply(":1\r\n", "RPUSH", "teng:031:l", "x");
            c.Reply("+OK\r\n", "RENAME", "teng:031:l", "teng:031:c");
            c.Reply("+list\r\n", "TYPE", "teng:031:c");
            c.Reply("+OK\r\n", "SET", "teng:031:e", "1");
            c.Reply("+OK\r\n", "RENAME", "teng:031:e", "teng:031:c");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:031:c");
            cases.Add(c);

            c = new EngineCase("T-ENG-032", "KeyCopyAsync", "COPY duplicates a value of any type with its expiry, needs REPLACE for an existing destination, and refuses itself");
            c.Reply("+OK\r\n", "SET", "teng:032:a", "v", "EXAT", "4102444800");
            c.Reply(":1\r\n", "COPY", "teng:032:a", "teng:032:b");
            c.Reply("$1\r\nv\r\n", "GET", "teng:032:b");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:032:b");
            c.Reply("+OK\r\n", "SET", "teng:032:a", "w");
            c.Reply(":0\r\n", "COPY", "teng:032:a", "teng:032:b");
            c.Reply("$1\r\nv\r\n", "GET", "teng:032:b");
            c.Reply(":1\r\n", "COPY", "teng:032:a", "teng:032:b", "REPLACE");
            c.Reply("$1\r\nw\r\n", "GET", "teng:032:b");
            c.Reply(":0\r\n", "COPY", "teng:032:missing", "teng:032:x");
            c.Reply(":0\r\n", "EXISTS", "teng:032:x");
            c.Reply("-ERR source and destination objects are the same\r\n", "COPY", "teng:032:a", "teng:032:a");
            c.Reply(":2\r\n", "RPUSH", "teng:032:l", "x", "y");
            c.Reply(":1\r\n", "COPY", "teng:032:l", "teng:032:l2");
            c.Reply(":3\r\n", "RPUSH", "teng:032:l", "z");
            c.Reply("*2\r\n$1\r\nx\r\n$1\r\ny\r\n", "LRANGE", "teng:032:l2", "0", "-1");
            c.Reply(":1\r\n", "HSET", "teng:032:h", "f", "v");
            c.Reply(":1\r\n", "COPY", "teng:032:h", "teng:032:h2");
            c.Reply("%1\r\n$1\r\nf\r\n$1\r\nv\r\n", "HGETALL", "teng:032:h2");
            c.Reply("-ERR syntax error\r\n", "COPY", "teng:032:a", "teng:032:b", "BAD");
            cases.Add(c);

            c = new EngineCase("T-ENG-033", "KeyMoveAsync", "MOVE moves a key to another database, refuses an existing destination key and the same database, and checks the index", "MOVE and COPY DB need a second database; the reference Redis is shared, so only database 15 is used there. The context is database 0 and its resolver maps databases 0 to 15");
            c.Reply("+OK\r\n", "SET", "teng:033:a", "v");
            c.EngineReply(":1\r\n", "MOVE", "teng:033:a", "1");
            c.EngineReply(":0\r\n", "EXISTS", "teng:033:a");
            c.EngineReply(":0\r\n", "MOVE", "teng:033:missing", "1");
            c.EngineReply("+OK\r\n", "SET", "teng:033:a", "w");
            c.EngineReply(":0\r\n", "MOVE", "teng:033:a", "1");
            c.EngineReply("$1\r\nw\r\n", "GET", "teng:033:a");
            c.EngineReply("+OK\r\n", "SET", "teng:033:c", "x");
            c.EngineReply(":0\r\n", "COPY", "teng:033:c", "teng:033:a", "DB", "1");
            c.EngineReply(":1\r\n", "COPY", "teng:033:c", "teng:033:n", "DB", "1");
            c.EngineReply(":0\r\n", "MOVE", "teng:033:n", "1");
            c.EngineReply("-ERR source and destination objects are the same\r\n", "MOVE", "teng:033:a", "0");
            c.EngineReply("-ERR source and destination objects are the same\r\n", "COPY", "teng:033:c", "teng:033:c", "DB", "0");
            c.EngineReply("-ERR DB index is out of range\r\n", "MOVE", "teng:033:a", "99999");
            c.EngineReply("-ERR DB index is out of range\r\n", "COPY", "teng:033:c", "teng:033:z", "DB", "99999");
            c.EngineReply("-ERR value is not an integer or out of range\r\n", "MOVE", "teng:033:a", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-034", "KeyExpireAsync", "EXPIRE, PEXPIRE, EXPIREAT, and PEXPIREAT apply NX, XX, GT, and LT, delete on a past time, and validate");
            c.Reply("+OK\r\n", "SET", "teng:034:a", "v");
            c.Reply(":1\r\n", "EXPIRE", "teng:034:a", "100");
            c.Reply(":0\r\n", "EXPIRE", "teng:034:missing", "100");
            c.Reply(":1\r\n", "EXPIREAT", "teng:034:a", "4102444800");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:034:a");
            c.Reply(":0\r\n", "EXPIREAT", "teng:034:a", "4102444900", "NX");
            c.Reply(":1\r\n", "EXPIREAT", "teng:034:a", "4102444900", "XX");
            c.Reply(":0\r\n", "EXPIREAT", "teng:034:a", "4102444000", "GT");
            c.Reply(":1\r\n", "EXPIREAT", "teng:034:a", "4102444000", "LT");
            c.Reply(":4102444000\r\n", "EXPIRETIME", "teng:034:a");
            c.Reply(":1\r\n", "PEXPIREAT", "teng:034:a", "4102444000123");
            c.Reply(":4102444000123\r\n", "PEXPIRETIME", "teng:034:a");
            c.Reply("+OK\r\n", "SET", "teng:034:b", "v");
            c.Reply(":0\r\n", "EXPIRE", "teng:034:b", "100", "XX");
            c.Reply(":0\r\n", "EXPIRE", "teng:034:b", "100", "GT");
            c.Reply(":1\r\n", "EXPIRE", "teng:034:b", "100", "LT");
            c.Reply(":1\r\n", "PERSIST", "teng:034:b");
            c.Reply(":1\r\n", "PEXPIREAT", "teng:034:b", "4102444800123", "NX");
            c.Reply(":4102444800123\r\n", "PEXPIRETIME", "teng:034:b");
            c.Reply("-ERR NX and XX, GT or LT options at the same time are not compatible\r\n", "EXPIRE", "teng:034:a", "10", "NX", "XX");
            c.Reply("-ERR GT and LT options at the same time are not compatible\r\n", "EXPIRE", "teng:034:a", "10", "GT", "LT");
            c.Reply("-ERR Unsupported option BAD\r\n", "EXPIRE", "teng:034:a", "10", "BAD");
            c.Reply("-ERR value is not an integer or out of range\r\n", "EXPIRE", "teng:034:a", "abc");
            c.Reply("-ERR invalid expire time in 'expire' command\r\n", "EXPIRE", "teng:034:a", "9223372036854775807");
            c.Reply("-ERR invalid expire time in 'pexpire' command\r\n", "PEXPIRE", "teng:034:a", "9223372036854775807");
            c.Reply(":1\r\n", "EXPIREAT", "teng:034:a", "1");
            c.Reply(":0\r\n", "EXISTS", "teng:034:a");
            c.Reply("+OK\r\n", "SET", "teng:034:c", "v");
            c.Reply(":1\r\n", "EXPIRE", "teng:034:c", "-1");
            c.Reply(":0\r\n", "EXISTS", "teng:034:c");
            c.Reply("+OK\r\n", "SET", "teng:034:d", "v");
            c.Reply(":1\r\n", "PEXPIRE", "teng:034:d", "0");
            c.Reply(":0\r\n", "EXISTS", "teng:034:d");
            cases.Add(c);

            c = new EngineCase("T-ENG-035", "KeyPersistAsync", "PERSIST removes an expiry, 0 without one or when missing");
            c.Reply("+OK\r\n", "SET", "teng:035:a", "v", "EXAT", "4102444800");
            c.Reply(":1\r\n", "PERSIST", "teng:035:a");
            c.Reply(":0\r\n", "PERSIST", "teng:035:a");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:035:a");
            c.Reply(":0\r\n", "PERSIST", "teng:035:missing");
            c.Reply(":1\r\n", "RPUSH", "teng:035:l", "x");
            c.Reply(":1\r\n", "EXPIREAT", "teng:035:l", "4102444800");
            c.Reply(":1\r\n", "PERSIST", "teng:035:l");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:035:l");
            cases.Add(c);

            c = new EngineCase("T-ENG-036", "KeyExpiryAsync", "TTL, PTTL, EXPIRETIME, and PEXPIRETIME report -2 when missing, -1 without expiry, and the stored time");
            c.Reply(":-2\r\n", "TTL", "teng:036:missing");
            c.Reply(":-2\r\n", "PTTL", "teng:036:missing");
            c.Reply(":-2\r\n", "EXPIRETIME", "teng:036:missing");
            c.Reply(":-2\r\n", "PEXPIRETIME", "teng:036:missing");
            c.Reply("+OK\r\n", "SET", "teng:036:a", "v");
            c.Reply(":-1\r\n", "TTL", "teng:036:a");
            c.Reply(":-1\r\n", "PTTL", "teng:036:a");
            c.Reply(":-1\r\n", "EXPIRETIME", "teng:036:a");
            c.Reply(":-1\r\n", "PEXPIRETIME", "teng:036:a");
            c.Reply("+OK\r\n", "SET", "teng:036:a", "v", "PXAT", "4102444800123");
            c.Reply(":4102444800\r\n", "EXPIRETIME", "teng:036:a");
            c.Reply(":4102444800123\r\n", "PEXPIRETIME", "teng:036:a");
            c.Pattern(":\\d+\\r\\n", "TTL", "teng:036:a");
            c.Pattern(":\\d+\\r\\n", "PTTL", "teng:036:a");
            c.Reply("+OK\r\n", "SET", "teng:036:b", "v", "EX", "1000");
            c.Pattern(":(999|1000)\\r\\n", "TTL", "teng:036:b");
            c.Pattern(":(99\\d{4}|1000000)\\r\\n", "PTTL", "teng:036:b");
            c.Reply(":1\r\n", "HSET", "teng:036:h", "f", "v");
            c.Reply(":1\r\n", "PEXPIREAT", "teng:036:h", "4102444800123");
            c.Reply(":4102444800123\r\n", "PEXPIRETIME", "teng:036:h");
            cases.Add(c);

            c = new EngineCase("T-ENG-037", "KeyScanAsync", "SCAN with a prefix MATCH returns every key in one page with cursor 0, filters by TYPE, and rejects a bad cursor");
            c.Reply("+OK\r\n", "MSET", "teng:037:a", "1", "teng:037:b", "2", "teng:037:c", "3");
            c.Reply(":1\r\n", "RPUSH", "teng:037:l", "x");
            c.Reply(":1\r\n", "SADD", "teng:037:s", "x");
            c.Unordered("*2\r\n$1\r\n0\r\n*5\r\n$10\r\nteng:037:s\r\n$10\r\nteng:037:b\r\n$10\r\nteng:037:c\r\n$10\r\nteng:037:a\r\n$10\r\nteng:037:l\r\n", "SCAN", "0", "MATCH", "teng:037:*", "COUNT", "100000");
            c.Unordered("*2\r\n$1\r\n0\r\n*3\r\n$10\r\nteng:037:b\r\n$10\r\nteng:037:c\r\n$10\r\nteng:037:a\r\n", "SCAN", "0", "MATCH", "teng:037:?", "COUNT", "100000", "TYPE", "string");
            c.Unordered("*2\r\n$1\r\n0\r\n*1\r\n$10\r\nteng:037:l\r\n", "SCAN", "0", "MATCH", "teng:037:*", "COUNT", "100000", "TYPE", "list");
            c.Reply("*2\r\n$1\r\n0\r\n*0\r\n", "SCAN", "0", "MATCH", "teng:037:zz*", "COUNT", "100000");
            c.Reply("-ERR invalid cursor\r\n", "SCAN", "abc");
            c.Reply("-ERR syntax error\r\n", "SCAN", "0", "COUNT", "0");
            c.EngineUnordered("*2\r\n$1\r\n0\r\n*5\r\n$10\r\nteng:037:a\r\n$10\r\nteng:037:b\r\n$10\r\nteng:037:c\r\n$10\r\nteng:037:l\r\n$10\r\nteng:037:s\r\n", "SCAN", "0", "COUNT", "100");
            c.EngineUnordered("*2\r\n$1\r\n0\r\n*1\r\n$10\r\nteng:037:s\r\n", "SCAN", "0", "TYPE", "set");
            cases.Add(c);

            c = new EngineCase("T-ENG-038", "KeyListAsync", "KEYS matches glob patterns over unexpired keys");
            c.Reply("+OK\r\n", "MSET", "teng:038:a", "1", "teng:038:ab", "2", "teng:038:b", "3");
            c.Reply("+OK\r\n", "SET", "teng:038:e", "1", "PXAT", "1");
            c.Unordered("*2\r\n$11\r\nteng:038:ab\r\n$10\r\nteng:038:a\r\n", "KEYS", "teng:038:a*");
            c.Unordered("*2\r\n$10\r\nteng:038:b\r\n$10\r\nteng:038:a\r\n", "KEYS", "teng:038:?");
            c.Unordered("*3\r\n$11\r\nteng:038:ab\r\n$10\r\nteng:038:b\r\n$10\r\nteng:038:a\r\n", "KEYS", "teng:038:[ab]*");
            c.Reply("*0\r\n", "KEYS", "teng:038:zz*");
            c.EngineUnordered("*3\r\n$10\r\nteng:038:a\r\n$11\r\nteng:038:ab\r\n$10\r\nteng:038:b\r\n", "KEYS", "*");
            cases.Add(c);

            c = new EngineCase("T-ENG-039", "KeyRandomAsync", "RANDOMKEY returns nil for an empty container and never an expired key", "RANDOMKEY over the shared reference database would return other cases' keys");
            c.EngineReply("_\r\n", "RANDOMKEY");
            c.EngineReply("+OK\r\n", "SET", "teng:039:a", "1");
            c.EngineReply("+OK\r\n", "SET", "teng:039:e", "1", "PXAT", "1");
            c.EngineReply("$10\r\nteng:039:a\r\n", "RANDOMKEY");
            c.EngineReply(":1\r\n", "DEL", "teng:039:a");
            c.EngineReply("_\r\n", "RANDOMKEY");
            cases.Add(c);

            c = new EngineCase("T-ENG-040", "KeyCountAsync", "DBSIZE counts the keys of the container", "DBSIZE over the shared reference database counts other cases' keys");
            c.EngineReply(":0\r\n", "DBSIZE");
            c.EngineReply("+OK\r\n", "MSET", "teng:040:a", "1", "teng:040:b", "2");
            c.EngineReply(":1\r\n", "RPUSH", "teng:040:l", "x");
            c.EngineReply(":3\r\n", "DBSIZE");
            c.EngineReply(":1\r\n", "DEL", "teng:040:a");
            c.EngineReply(":2\r\n", "DBSIZE");
            c.EngineReply("$1\r\nx\r\n", "LPOP", "teng:040:l");
            c.EngineReply(":1\r\n", "DBSIZE");
            cases.Add(c);

            c = new EngineCase("T-ENG-041", "KeyFlushAsync", "FLUSHDB deletes every key in SYNC and ASYNC modes and rejects other options", "FLUSHDB is never sent to the shared reference Redis");
            c.EngineReply("+OK\r\n", "MSET", "teng:041:a", "1", "teng:041:b", "2");
            c.EngineReply(":1\r\n", "RPUSH", "teng:041:l", "x");
            c.EngineReply("+OK\r\n", "FLUSHDB");
            c.EngineReply(":0\r\n", "DBSIZE");
            c.EngineReply(":0\r\n", "EXISTS", "teng:041:a", "teng:041:l");
            c.EngineReply("+OK\r\n", "SET", "teng:041:a", "1");
            c.EngineReply("+OK\r\n", "FLUSHDB", "ASYNC");
            c.EngineReply(":0\r\n", "DBSIZE");
            c.EngineReply("+OK\r\n", "SET", "teng:041:a", "1");
            c.EngineReply("+OK\r\n", "FLUSHDB", "SYNC");
            c.EngineReply("_\r\n", "GET", "teng:041:a");
            c.EngineReply("-ERR syntax error\r\n", "FLUSHDB", "BAD");
            cases.Add(c);

            c = new EngineCase("T-ENG-042", "KeyObjectAsync", "OBJECT ENCODING names Redis's encodings, REFCOUNT is 1, FREQ and IDLETIME follow the eviction policy");
            c.Reply(":1\r\n", "RPUSH", "teng:042:l", "a");
            c.Reply("$8\r\nlistpack\r\n", "OBJECT", "ENCODING", "teng:042:l");
            c.Reply("+OK\r\n", "SET", "teng:042:i", "123");
            c.Reply("$3\r\nint\r\n", "OBJECT", "ENCODING", "teng:042:i");
            c.Reply("+OK\r\n", "SET", "teng:042:e", "short");
            c.Reply("$6\r\nembstr\r\n", "OBJECT", "ENCODING", "teng:042:e");
            c.Reply("+OK\r\n", "SET", "teng:042:r", "0123456789012345678901234567890123456789abcdef");
            c.Reply("$3\r\nraw\r\n", "OBJECT", "ENCODING", "teng:042:r");
            c.Reply(":6\r\n", "APPEND", "teng:042:e", "x");
            c.Reply("$3\r\nraw\r\n", "OBJECT", "ENCODING", "teng:042:e");
            c.Reply(":2\r\n", "SADD", "teng:042:s", "1", "2");
            c.Reply("$6\r\nintset\r\n", "OBJECT", "ENCODING", "teng:042:s");
            c.Reply(":1\r\n", "SADD", "teng:042:t", "a");
            c.Reply("$8\r\nlistpack\r\n", "OBJECT", "ENCODING", "teng:042:t");
            c.Reply(":1\r\n", "HSET", "teng:042:h", "f", "v");
            c.Reply("$8\r\nlistpack\r\n", "OBJECT", "ENCODING", "teng:042:h");
            c.Reply(":1\r\n", "ZADD", "teng:042:z", "1", "a");
            c.Reply("$8\r\nlistpack\r\n", "OBJECT", "ENCODING", "teng:042:z");
            c.Reply("$3\r\n1-1\r\n", "XADD", "teng:042:x", "1-1", "f", "v");
            c.Reply("$6\r\nstream\r\n", "OBJECT", "ENCODING", "teng:042:x");
            c.Reply(":1\r\n", "PFADD", "teng:042:p", "a");
            c.Reply("$3\r\nraw\r\n", "OBJECT", "ENCODING", "teng:042:p");
            c.Reply("_\r\n", "OBJECT", "ENCODING", "teng:042:missing");
            c.Reply(":1\r\n", "OBJECT", "REFCOUNT", "teng:042:r");
            c.Reply("_\r\n", "OBJECT", "REFCOUNT", "teng:042:missing");
            c.Reply("-ERR unknown subcommand 'BAD'. Try OBJECT HELP.\r\n", "OBJECT", "BAD", "teng:042:r");
            c.EnginePattern("(:\\d+|-ERR An LFU maxmemory policy is not selected, access frequency not tracked\\. Please note that when switching between policies at runtime LRU and LFU data will take some time to adjust\\.)\\r\\n", "OBJECT", "FREQ", "teng:042:r");
            c.EnginePattern("(:\\d+|-ERR An LFU maxmemory policy is selected, idle time not tracked\\. Please note that when switching between policies at runtime LRU and LFU data will take some time to adjust\\.)\\r\\n", "OBJECT", "IDLETIME", "teng:042:r");
            c.EngineReply("_\r\n", "OBJECT", "FREQ", "teng:042:missing");
            c.EngineReply("_\r\n", "OBJECT", "IDLETIME", "teng:042:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-043", "KeyMemoryUsageAsync", "MEMORY USAGE is a positive byte count for an existing key and nil when missing", "MEMORY USAGE is allocator-specific; Redis's byte counts are not a contract");
            c.EngineReply("+OK\r\n", "SET", "teng:043:a", "v");
            c.EnginePattern(":[1-9]\\d*\\r\\n", "MEMORY", "USAGE", "teng:043:a");
            c.EnginePattern(":[1-9]\\d*\\r\\n", "MEMORY", "USAGE", "teng:043:a", "SAMPLES", "0");
            c.EngineReply(":3\r\n", "RPUSH", "teng:043:l", "a", "b", "c");
            c.EnginePattern(":[1-9]\\d*\\r\\n", "MEMORY", "USAGE", "teng:043:l");
            c.EngineReply("_\r\n", "MEMORY", "USAGE", "teng:043:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-044", "KeySortAsync", "SORT and SORT_RO order numerically or with ALPHA, apply LIMIT, BY, GET, and STORE, and sort lists, sets, and sorted sets");
            c.Reply(":3\r\n", "RPUSH", "teng:044:l", "3", "1", "2");
            c.Reply("*3\r\n$1\r\n1\r\n$1\r\n2\r\n$1\r\n3\r\n", "SORT", "teng:044:l");
            c.Reply("*3\r\n$1\r\n3\r\n$1\r\n2\r\n$1\r\n1\r\n", "SORT", "teng:044:l", "DESC");
            c.Reply("*1\r\n$1\r\n2\r\n", "SORT", "teng:044:l", "LIMIT", "1", "1");
            c.Reply("*2\r\n$1\r\n2\r\n$1\r\n3\r\n", "SORT", "teng:044:l", "LIMIT", "1", "-1");
            c.Reply(":3\r\n", "RPUSH", "teng:044:w", "b", "a", "c");
            c.Reply("*3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "SORT", "teng:044:w", "ALPHA");
            c.Reply("*2\r\n$1\r\nc\r\n$1\r\nb\r\n", "SORT", "teng:044:w", "ALPHA", "DESC", "LIMIT", "0", "2");
            c.Reply("-ERR One or more scores can't be converted into double\r\n", "SORT", "teng:044:w");
            c.Reply("+OK\r\n", "MSET", "teng:044:w_1", "30", "teng:044:w_2", "10", "teng:044:w_3", "20");
            c.Reply("*3\r\n$1\r\n2\r\n$1\r\n3\r\n$1\r\n1\r\n", "SORT", "teng:044:l", "BY", "teng:044:w_*");
            c.Reply("*3\r\n$1\r\n3\r\n$1\r\n1\r\n$1\r\n2\r\n", "SORT", "teng:044:l", "BY", "nosort");
            c.Reply("*6\r\n$1\r\n2\r\n$2\r\n10\r\n$1\r\n3\r\n$2\r\n20\r\n$1\r\n1\r\n$2\r\n30\r\n", "SORT", "teng:044:l", "BY", "teng:044:w_*", "GET", "#", "GET", "teng:044:w_*");
            c.Reply(":3\r\n", "SORT", "teng:044:l", "STORE", "teng:044:d");
            c.Reply("*3\r\n$1\r\n1\r\n$1\r\n2\r\n$1\r\n3\r\n", "LRANGE", "teng:044:d", "0", "-1");
            c.Reply(":0\r\n", "SORT", "teng:044:missing", "STORE", "teng:044:d");
            c.Reply(":0\r\n", "EXISTS", "teng:044:d");
            c.Reply(":2\r\n", "SADD", "teng:044:s", "5", "4");
            c.Reply("*2\r\n$1\r\n4\r\n$1\r\n5\r\n", "SORT", "teng:044:s");
            c.Reply(":2\r\n", "ZADD", "teng:044:z", "1", "c", "2", "b");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "SORT", "teng:044:z", "ALPHA");
            c.Reply("*0\r\n", "SORT", "teng:044:missing");
            c.Reply("*3\r\n$1\r\n3\r\n$1\r\n2\r\n$1\r\n1\r\n", "SORT_RO", "teng:044:l", "DESC");
            c.Reply("+OK\r\n", "SET", "teng:044:str", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SORT", "teng:044:str");
            c.Reply("-ERR syntax error\r\n", "SORT", "teng:044:l", "LIMIT", "1");
            c.Reply("-ERR syntax error\r\n", "SORT", "teng:044:l", "BAD");
            cases.Add(c);
        }
    }
}
