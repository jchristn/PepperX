namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Sets.ISetEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class SetEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-075", "SetAddAsync", "SADD counts new members and refuses another type");
            c.Reply(":2\r\n", "SADD", "teng:075:s", "a", "b", "a");
            c.Reply(":1\r\n", "SADD", "teng:075:s", "b", "c");
            c.Unordered("~3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "SMEMBERS", "teng:075:s");
            c.Reply(":3\r\n", "SADD", "teng:075:i", "3", "1", "2");
            c.Reply(":3\r\n", "SCARD", "teng:075:i");
            c.Reply("+OK\r\n", "SET", "teng:075:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SADD", "teng:075:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-076", "SetRemoveAsync", "SREM counts removed members and deletes an emptied set");
            c.Reply(":3\r\n", "SADD", "teng:076:s", "a", "b", "c");
            c.Reply(":1\r\n", "SREM", "teng:076:s", "a", "z", "a");
            c.Reply(":2\r\n", "SREM", "teng:076:s", "b", "c");
            c.Reply(":0\r\n", "EXISTS", "teng:076:s");
            c.Reply(":0\r\n", "SREM", "teng:076:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:076:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SREM", "teng:076:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-077", "SetMembersAsync", "SMEMBERS returns every member as a set, empty when missing");
            c.Reply(":3\r\n", "SADD", "teng:077:s", "c", "a", "b");
            c.Unordered("~3\r\n$1\r\nc\r\n$1\r\na\r\n$1\r\nb\r\n", "SMEMBERS", "teng:077:s");
            c.Reply(":3\r\n", "SADD", "teng:077:i", "3", "1", "2");
            c.Unordered("~3\r\n$1\r\n1\r\n$1\r\n2\r\n$1\r\n3\r\n", "SMEMBERS", "teng:077:i");
            c.Reply("~0\r\n", "SMEMBERS", "teng:077:missing");
            c.Reply("+OK\r\n", "SET", "teng:077:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SMEMBERS", "teng:077:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-078", "SetContainsAsync", "SISMEMBER and SMISMEMBER report membership");
            c.Reply(":2\r\n", "SADD", "teng:078:s", "a", "b");
            c.Reply(":1\r\n", "SISMEMBER", "teng:078:s", "a");
            c.Reply(":0\r\n", "SISMEMBER", "teng:078:s", "z");
            c.Reply(":0\r\n", "SISMEMBER", "teng:078:missing", "a");
            c.Reply("*3\r\n:1\r\n:0\r\n:1\r\n", "SMISMEMBER", "teng:078:s", "a", "z", "b");
            c.Reply("*2\r\n:0\r\n:0\r\n", "SMISMEMBER", "teng:078:missing", "a", "b");
            c.Reply("+OK\r\n", "SET", "teng:078:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SISMEMBER", "teng:078:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-079", "SetCardinalityAsync", "SCARD counts members, 0 when missing");
            c.Reply(":3\r\n", "SADD", "teng:079:s", "a", "b", "c");
            c.Reply(":3\r\n", "SCARD", "teng:079:s");
            c.Reply(":0\r\n", "SCARD", "teng:079:missing");
            c.Reply("+OK\r\n", "SET", "teng:079:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SCARD", "teng:079:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-080", "SetPopAsync", "SPOP removes one or a count of members, deletes an emptied set, and validates the count");
            c.Reply(":1\r\n", "SADD", "teng:080:s", "a");
            c.Reply("$1\r\na\r\n", "SPOP", "teng:080:s");
            c.Reply(":0\r\n", "EXISTS", "teng:080:s");
            c.Reply("_\r\n", "SPOP", "teng:080:s");
            c.Reply("~0\r\n", "SPOP", "teng:080:s", "2");
            c.Reply(":3\r\n", "SADD", "teng:080:t", "a", "b", "c");
            c.Unordered("~3\r\n$1\r\nc\r\n$1\r\nb\r\n$1\r\na\r\n", "SPOP", "teng:080:t", "5");
            c.Reply(":0\r\n", "EXISTS", "teng:080:t");
            c.Reply(":1\r\n", "SADD", "teng:080:u", "x");
            c.Reply("~0\r\n", "SPOP", "teng:080:u", "0");
            c.Reply(":1\r\n", "SCARD", "teng:080:u");
            c.Reply("-ERR value is out of range, must be positive\r\n", "SPOP", "teng:080:u", "-1");
            c.Reply("+OK\r\n", "SET", "teng:080:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SPOP", "teng:080:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-081", "SetRandomMemberAsync", "SRANDMEMBER follows Redis's count rules and leaves the set unchanged");
            c.Reply(":1\r\n", "SADD", "teng:081:s", "a");
            c.Reply("$1\r\na\r\n", "SRANDMEMBER", "teng:081:s");
            c.Reply("*3\r\n$1\r\na\r\n$1\r\na\r\n$1\r\na\r\n", "SRANDMEMBER", "teng:081:s", "-3");
            c.Reply("*1\r\n$1\r\na\r\n", "SRANDMEMBER", "teng:081:s", "3");
            c.Reply(":2\r\n", "SADD", "teng:081:s", "b", "c");
            c.Unordered("*3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "SRANDMEMBER", "teng:081:s", "10");
            c.Reply("*0\r\n", "SRANDMEMBER", "teng:081:s", "0");
            c.Reply("_\r\n", "SRANDMEMBER", "teng:081:missing");
            c.Reply("*0\r\n", "SRANDMEMBER", "teng:081:missing", "3");
            c.Reply(":3\r\n", "SCARD", "teng:081:s");
            c.Reply("+OK\r\n", "SET", "teng:081:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SRANDMEMBER", "teng:081:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-082", "SetMoveAsync", "SMOVE moves a member, deletes an emptied source, and checks the destination type");
            c.Reply(":2\r\n", "SADD", "teng:082:a", "x", "y");
            c.Reply(":1\r\n", "SMOVE", "teng:082:a", "teng:082:b", "x");
            c.Reply(":0\r\n", "SMOVE", "teng:082:a", "teng:082:b", "z");
            c.Reply(":1\r\n", "SMOVE", "teng:082:a", "teng:082:b", "y");
            c.Reply(":0\r\n", "EXISTS", "teng:082:a");
            c.Unordered("~2\r\n$1\r\nx\r\n$1\r\ny\r\n", "SMEMBERS", "teng:082:b");
            c.Reply(":0\r\n", "SMOVE", "teng:082:missing", "teng:082:b", "x");
            c.Reply("+OK\r\n", "SET", "teng:082:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SMOVE", "teng:082:b", "teng:082:s", "x");
            c.Reply(":2\r\n", "SCARD", "teng:082:b");
            c.Reply(":1\r\n", "SMOVE", "teng:082:b", "teng:082:b", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SMOVE", "teng:082:s", "teng:082:b", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-083", "SetCombineAsync", "SUNION, SINTER, and SDIFF combine sets, treating a missing key as empty");
            c.Reply(":4\r\n", "SADD", "teng:083:a", "a", "b", "c", "d");
            c.Reply(":1\r\n", "SADD", "teng:083:b", "c");
            c.Reply(":3\r\n", "SADD", "teng:083:c", "a", "c", "e");
            c.Unordered("~5\r\n$1\r\nd\r\n$1\r\ne\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "SUNION", "teng:083:a", "teng:083:b", "teng:083:c");
            c.Unordered("~1\r\n$1\r\nc\r\n", "SINTER", "teng:083:a", "teng:083:b", "teng:083:c");
            c.Unordered("~2\r\n$1\r\nb\r\n$1\r\nd\r\n", "SDIFF", "teng:083:a", "teng:083:b", "teng:083:c");
            c.Reply("~0\r\n", "SINTER", "teng:083:a", "teng:083:missing");
            c.Reply("~0\r\n", "SDIFF", "teng:083:missing", "teng:083:a");
            c.Unordered("~4\r\n$1\r\nc\r\n$1\r\nb\r\n$1\r\na\r\n$1\r\nd\r\n", "SUNION", "teng:083:a", "teng:083:missing");
            c.Unordered("~4\r\n$1\r\nc\r\n$1\r\nb\r\n$1\r\na\r\n$1\r\nd\r\n", "SDIFF", "teng:083:a");
            c.Reply("+OK\r\n", "SET", "teng:083:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SUNION", "teng:083:a", "teng:083:x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SINTER", "teng:083:missing", "teng:083:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-084", "SetCombineStoreAsync", "SUNIONSTORE, SINTERSTORE, and SDIFFSTORE replace the destination and delete it for an empty result");
            c.Reply(":4\r\n", "SADD", "teng:084:a", "a", "b", "c", "d");
            c.Reply(":1\r\n", "SADD", "teng:084:b", "c");
            c.Reply(":3\r\n", "SADD", "teng:084:c", "a", "c", "e");
            c.Reply(":3\r\n", "SUNIONSTORE", "teng:084:d", "teng:084:b", "teng:084:c");
            c.Unordered("~3\r\n$1\r\nc\r\n$1\r\na\r\n$1\r\ne\r\n", "SMEMBERS", "teng:084:d");
            c.Reply(":0\r\n", "SINTERSTORE", "teng:084:d", "teng:084:a", "teng:084:missing");
            c.Reply(":0\r\n", "EXISTS", "teng:084:d");
            c.Reply(":2\r\n", "SDIFFSTORE", "teng:084:d", "teng:084:a", "teng:084:c");
            c.Unordered("~2\r\n$1\r\nb\r\n$1\r\nd\r\n", "SMEMBERS", "teng:084:d");
            c.Reply("+OK\r\n", "SET", "teng:084:x", "str");
            c.Reply(":2\r\n", "SINTERSTORE", "teng:084:x", "teng:084:a", "teng:084:c");
            c.Reply("+set\r\n", "TYPE", "teng:084:x");
            c.Reply(":4\r\n", "SUNIONSTORE", "teng:084:d", "teng:084:a", "teng:084:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-085", "SetCombineCardinalityAsync", "SINTERCARD, SUNIONCARD, and SDIFFCARD count the result, capped by LIMIT");
            c.Reply(":4\r\n", "SADD", "teng:085:a", "a", "b", "c", "d");
            c.Reply(":3\r\n", "SADD", "teng:085:c", "a", "c", "e");
            c.Reply(":2\r\n", "SINTERCARD", "2", "teng:085:a", "teng:085:c");
            c.Reply(":1\r\n", "SINTERCARD", "2", "teng:085:a", "teng:085:c", "LIMIT", "1");
            c.Reply(":2\r\n", "SINTERCARD", "2", "teng:085:a", "teng:085:c", "LIMIT", "0");
            c.Reply(":0\r\n", "SINTERCARD", "2", "teng:085:a", "teng:085:missing");
            c.Reply(":5\r\n", "SUNIONCARD", "2", "teng:085:a", "teng:085:c");
            c.Reply(":3\r\n", "SUNIONCARD", "2", "teng:085:a", "teng:085:c", "LIMIT", "3");
            c.Reply(":2\r\n", "SDIFFCARD", "2", "teng:085:a", "teng:085:c");
            c.Reply(":0\r\n", "SDIFFCARD", "1", "teng:085:missing");
            c.Reply("-ERR numkeys should be greater than 0\r\n", "SINTERCARD", "0", "teng:085:a");
            c.Reply("-ERR Number of keys can't be greater than number of args\r\n", "SINTERCARD", "3", "teng:085:a", "teng:085:c");
            c.Reply("-ERR LIMIT can't be negative\r\n", "SINTERCARD", "2", "teng:085:a", "teng:085:c", "LIMIT", "-1");
            c.Reply("+OK\r\n", "SET", "teng:085:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SINTERCARD", "1", "teng:085:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-086", "SetScanAsync", "SSCAN returns every member of a small set in one page, with MATCH, and rejects a bad cursor");
            c.Reply(":3\r\n", "SADD", "teng:086:s", "a", "b", "c");
            c.Unordered("*2\r\n$1\r\n0\r\n*3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "SSCAN", "teng:086:s", "0", "COUNT", "1000");
            c.Unordered("*2\r\n$1\r\n0\r\n*1\r\n$1\r\na\r\n", "SSCAN", "teng:086:s", "0", "MATCH", "a*", "COUNT", "1000");
            c.Reply("*2\r\n$1\r\n0\r\n*0\r\n", "SSCAN", "teng:086:missing", "0");
            c.Reply("-ERR invalid cursor\r\n", "SSCAN", "teng:086:s", "x");
            c.Reply("+OK\r\n", "SET", "teng:086:x", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SSCAN", "teng:086:x", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-086a", "SetAddExAsync", "SADDEX adds members with an expiry, keeps or clears it, honors MNX and MXX, deletes on a past time, and rejects bad arguments with Redis's errors");
            c.Reply(":1\r\n", "SADDEX", "teng:086a:k", "PXAT", "4102444800000", "MEMBERS", "2", "a", "b");
            c.Reply("*2\r\n:4102444800000\r\n:4102444800000\r\n", "SPEXPIRETIME", "teng:086a:k", "MEMBERS", "2", "a", "b");
            c.Reply(":0\r\n", "SADDEX", "teng:086a:k", "PXAT", "4102444800000", "MEMBERS", "1", "a");
            c.Reply(":1\r\n", "SADDEX", "teng:086a:k", "MEMBERS", "1", "a");
            c.Reply("*1\r\n:-1\r\n", "SPEXPIRETIME", "teng:086a:k", "MEMBERS", "1", "a");
            c.Reply(":1\r\n", "SADDEX", "teng:086a:k", "KEEPTTL", "MEMBERS", "2", "b", "c");
            c.Reply("*2\r\n:4102444800000\r\n:-1\r\n", "SPEXPIRETIME", "teng:086a:k", "MEMBERS", "2", "b", "c");
            c.Reply(":0\r\n", "SADDEX", "teng:086a:k", "MNX", "EX", "100", "MEMBERS", "2", "c", "d");
            c.Reply(":0\r\n", "SADDEX", "teng:086a:k", "MXX", "EX", "100", "MEMBERS", "2", "c", "d");
            c.Reply(":0\r\n", "SADDEX", "teng:086a:missing", "MXX", "EX", "100", "MEMBERS", "1", "a");
            c.Reply(":0\r\n", "EXISTS", "teng:086a:missing");
            c.Reply(":1\r\n", "SADDEX", "teng:086a:k", "PXAT", "1", "MEMBERS", "2", "a", "zz");
            c.Reply(":2\r\n", "SCARD", "teng:086a:k");
            c.Reply(":0\r\n", "SADDEX", "teng:086a:n", "PXAT", "1", "MEMBERS", "1", "a");
            c.Reply(":0\r\n", "EXISTS", "teng:086a:n");
            c.Reply("$10\r\nlistpackex\r\n", "OBJECT", "ENCODING", "teng:086a:k");
            c.Reply(":1\r\n", "SADDEX", "teng:086a:k", "MNX", "MEMBERS", "1", "d");
            c.Reply(":1\r\n", "SADDEX", "teng:086a:k", "MXX", "EXAT", "4102444800", "MEMBERS", "2", "b", "d");
            c.Reply("*3\r\n:4102444800\r\n:-1\r\n:4102444800\r\n", "SEXPIRETIME", "teng:086a:k", "MEMBERS", "3", "b", "c", "d");
            c.Reply("-ERR invalid number of members\r\n", "SADDEX", "teng:086a:k", "MEMBERS", "0", "a");
            c.Reply("-ERR invalid number of members\r\n", "SADDEX", "teng:086a:k", "MEMBERS", "x", "a");
            c.Reply("-ERR wrong number of arguments for 'saddex' command\r\n", "SADDEX", "teng:086a:k", "EX", "10", "MEMBERS");
            c.Reply("-ERR wrong number of arguments\r\n", "SADDEX", "teng:086a:k", "MEMBERS", "3", "a", "b");
            c.Reply("-ERR Only one of EX, PX, EXAT, PXAT or KEEPTTL arguments can be specified\r\n", "SADDEX", "teng:086a:k", "EX", "10", "PX", "10", "MEMBERS", "1", "a");
            c.Reply("-ERR Only one of EX, PX, EXAT, PXAT or KEEPTTL arguments can be specified\r\n", "SADDEX", "teng:086a:k", "KEEPTTL", "EX", "1", "MEMBERS", "1", "a");
            c.Reply("-ERR Only one of MXX or MNX arguments can be specified\r\n", "SADDEX", "teng:086a:k", "MXX", "MNX", "MEMBERS", "1", "a");
            c.Reply("-ERR missing expire time\r\n", "SADDEX", "teng:086a:k", "MEMBERS", "1", "a", "EX");
            c.Reply("-ERR unknown argument: FOO\r\n", "SADDEX", "teng:086a:k", "FOO", "MEMBERS", "1", "a");
            c.Reply("-ERR missing MEMBERS argument\r\n", "SADDEX", "teng:086a:k", "EX", "10", "MXX");
            c.Reply("-ERR invalid expire time, must be >= 0\r\n", "SADDEX", "teng:086a:k", "EX", "-1", "MEMBERS", "1", "a");
            c.Reply("-ERR invalid expire time in 'saddex' command\r\n", "SADDEX", "teng:086a:k", "EX", "70368744178", "MEMBERS", "1", "a");
            c.Reply("-ERR value is not an integer or out of range\r\n", "SADDEX", "teng:086a:k", "EX", "x", "MEMBERS", "1", "a");
            c.Reply("-ERR MEMBERS keyword specified multiple times\r\n", "SADDEX", "teng:086a:k", "MEMBERS", "1", "a", "MEMBERS", "1", "b");
            c.Reply("+OK\r\n", "SET", "teng:086a:str", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SADDEX", "teng:086a:str", "MEMBERS", "1", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-086b", "SetMemberExpireAsync", "SEXPIRE and its variants set member expiries under NX, XX, GT, and LT, delete on a zero time, report -2 for missing members, and reject bad arguments");
            c.Reply(":4\r\n", "SADD", "teng:086b:k", "a", "b", "c", "d");
            c.Reply("*2\r\n:1\r\n:-2\r\n", "SEXPIREAT", "teng:086b:k", "4102444800", "MEMBERS", "2", "a", "x");
            c.Reply("*2\r\n:0\r\n:1\r\n", "SPEXPIREAT", "teng:086b:k", "4102444800000", "NX", "MEMBERS", "2", "a", "b");
            c.Reply("*3\r\n:4102444800000\r\n:4102444800000\r\n:-1\r\n", "SPEXPIRETIME", "teng:086b:k", "MEMBERS", "3", "a", "b", "c");
            c.Reply("*3\r\n:1\r\n:1\r\n:0\r\n", "SPEXPIREAT", "teng:086b:k", "4102444900000", "GT", "MEMBERS", "3", "a", "b", "c");
            c.Reply("*3\r\n:1\r\n:1\r\n:1\r\n", "SPEXPIREAT", "teng:086b:k", "4102444700000", "LT", "MEMBERS", "3", "a", "b", "c");
            c.Reply("*2\r\n:1\r\n:0\r\n", "SPEXPIREAT", "teng:086b:k", "4102444700000", "XX", "MEMBERS", "2", "c", "d");
            c.Reply("*4\r\n:4102444700000\r\n:4102444700000\r\n:4102444700000\r\n:-1\r\n", "SPEXPIRETIME", "teng:086b:k", "MEMBERS", "4", "a", "b", "c", "d");
            c.Reply("*1\r\n:2\r\n", "SEXPIRE", "teng:086b:k", "0", "MEMBERS", "1", "d");
            c.Reply("*2\r\n:2\r\n:-2\r\n", "SPEXPIRE", "teng:086b:k", "0", "MEMBERS", "2", "c", "c");
            c.Unordered("~2\r\n$1\r\na\r\n$1\r\nb\r\n", "SMEMBERS", "teng:086b:k");
            c.Reply("*2\r\n:-2\r\n:-2\r\n", "SEXPIRE", "teng:086b:missing", "10", "MEMBERS", "2", "a", "b");
            c.Reply("*1\r\n:0\r\n", "SEXPIRE", "teng:086b:k", "10", "NX", "NX", "MEMBERS", "1", "a");
            c.Reply("-ERR Parameter `numMembers` should be greater than 0\r\n", "SEXPIRE", "teng:086b:k", "10", "MEMBERS", "0", "a");
            c.Reply("-ERR Parameter `numMembers` should be greater than 0\r\n", "SEXPIRE", "teng:086b:k", "10", "MEMBERS", "x", "a");
            c.Reply("-ERR wrong number of arguments\r\n", "SEXPIRE", "teng:086b:k", "10", "MEMBERS", "3", "a", "b");
            c.Reply("-ERR MEMBERS requires at least nummembers and one member argument\r\n", "SEXPIRE", "teng:086b:k", "10", "NX", "MEMBERS", "1");
            c.Reply("-ERR Multiple condition flags specified\r\n", "SEXPIRE", "teng:086b:k", "10", "NX", "XX", "MEMBERS", "1", "a");
            c.Reply("-ERR Multiple condition flags specified\r\n", "SEXPIRE", "teng:086b:k", "10", "XX", "MEMBERS", "1", "a", "NX");
            c.Reply("-ERR unknown argument: FOO\r\n", "SEXPIRE", "teng:086b:k", "10", "FOO", "1", "a");
            c.Reply("-ERR missing MEMBERS argument\r\n", "SEXPIRE", "teng:086b:k", "10", "NX", "GT", "LT");
            c.Reply("-ERR invalid expire time, must be >= 0\r\n", "SEXPIRE", "teng:086b:k", "-1", "MEMBERS", "1", "a");
            c.Reply("-ERR value is not an integer or out of range\r\n", "SEXPIRE", "teng:086b:k", "x", "MEMBERS", "1", "a");
            c.Reply("-ERR invalid expire time in 'sexpire' command\r\n", "SEXPIRE", "teng:086b:k", "70368744178", "MEMBERS", "1", "a");
            c.Reply("-ERR invalid expire time in 'spexpireat' command\r\n", "SPEXPIREAT", "teng:086b:k", "70368744177664", "MEMBERS", "1", "a");
            c.Reply("-ERR MEMBERS keyword specified multiple times\r\n", "SEXPIRE", "teng:086b:k", "10", "MEMBERS", "1", "a", "MEMBERS", "1", "b");
            c.Reply("+OK\r\n", "SET", "teng:086b:str", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SEXPIRE", "teng:086b:str", "10", "MEMBERS", "1", "a");
            c.Reply("*2\r\n:2\r\n:2\r\n", "SEXPIRE", "teng:086b:k", "0", "MEMBERS", "2", "a", "b");
            c.Reply(":0\r\n", "EXISTS", "teng:086b:k");
            cases.Add(c);

            c = new EngineCase("T-ENG-086c", "SetMemberPersistAsync", "SPERSIST removes member expiries (1), reports -1 without one and -2 for missing members, and keeps the listpackex encoding");
            c.Reply(":3\r\n", "SADD", "teng:086c:k", "a", "b", "c");
            c.Reply("*2\r\n:1\r\n:1\r\n", "SPEXPIREAT", "teng:086c:k", "4102444800000", "MEMBERS", "2", "a", "b");
            c.Reply("*4\r\n:1\r\n:-1\r\n:-2\r\n:-1\r\n", "SPERSIST", "teng:086c:k", "MEMBERS", "4", "a", "c", "x", "a");
            c.Reply("*3\r\n:-1\r\n:4102444800000\r\n:-1\r\n", "SPEXPIRETIME", "teng:086c:k", "MEMBERS", "3", "a", "b", "c");
            c.Reply("*1\r\n:-2\r\n", "SPERSIST", "teng:086c:missing", "MEMBERS", "1", "a");
            c.Reply("$10\r\nlistpackex\r\n", "OBJECT", "ENCODING", "teng:086c:k");
            c.Reply("*1\r\n:1\r\n", "SPERSIST", "teng:086c:k", "MEMBERS", "1", "b");
            c.Reply("-ERR Number of members must be a positive integer\r\n", "SPERSIST", "teng:086c:k", "MEMBERS", "0", "a");
            c.Reply("-ERR Number of members must be a positive integer\r\n", "SPERSIST", "teng:086c:k", "MEMBERS", "x", "a");
            c.Reply("-ERR Number of members must be a positive integer\r\n", "SPERSIST", "teng:086c:k", "MEMBERS", "-1", "a");
            c.Reply("-ERR The `nummembers` parameter must match the number of arguments\r\n", "SPERSIST", "teng:086c:k", "MEMBERS", "2", "a");
            c.Reply("-ERR Mandatory argument MEMBERS is missing or not at the right position\r\n", "SPERSIST", "teng:086c:k", "FOO", "1", "a");
            c.Reply("+OK\r\n", "SET", "teng:086c:str", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SPERSIST", "teng:086c:str", "MEMBERS", "1", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-086d", "SetMemberExpiryAsync", "STTL, SPTTL, SEXPIRETIME, and SPEXPIRETIME report each member's expiry (-1 without one, -2 when missing) and reject bad arguments");
            c.Reply(":2\r\n", "SADD", "teng:086d:k", "a", "b");
            c.Reply("*1\r\n:1\r\n", "SPEXPIREAT", "teng:086d:k", "4102444800500", "MEMBERS", "1", "a");
            c.Reply("*3\r\n:4102444801\r\n:-1\r\n:-2\r\n", "SEXPIRETIME", "teng:086d:k", "MEMBERS", "3", "a", "b", "x");
            c.Reply("*3\r\n:4102444800500\r\n:-1\r\n:-2\r\n", "SPEXPIRETIME", "teng:086d:k", "MEMBERS", "3", "a", "b", "x");
            c.Reply("*2\r\n:-1\r\n:-2\r\n", "STTL", "teng:086d:k", "MEMBERS", "2", "b", "x");
            c.Reply("*1\r\n:-2\r\n", "SPTTL", "teng:086d:missing", "MEMBERS", "1", "a");
            c.Reply("*1\r\n:1\r\n", "SPEXPIRE", "teng:086d:k", "100000", "MEMBERS", "1", "b");
            c.Reply("*1\r\n:100\r\n", "STTL", "teng:086d:k", "MEMBERS", "1", "b");
            c.Pattern("\\*1\\r\\n:(99\\d\\d\\d|100000)\\r\\n", "SPTTL", "teng:086d:k", "MEMBERS", "1", "b");
            c.Reply("-ERR The `nummembers` parameter must match the number of arguments\r\n", "STTL", "teng:086d:k", "MEMBERS", "1", "a", "b");
            c.Reply("-ERR Mandatory argument MEMBERS is missing or not at the right position\r\n", "STTL", "teng:086d:k", "MEMBRS", "1", "a");
            c.Reply("-ERR Number of members must be a positive integer\r\n", "SPTTL", "teng:086d:k", "MEMBERS", "0", "a");
            c.Reply("+OK\r\n", "SET", "teng:086d:str", "x");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "SEXPIRETIME", "teng:086d:str", "MEMBERS", "1", "a");
            cases.Add(c);
        }
    }
}
