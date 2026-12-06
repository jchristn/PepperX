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
        }
    }
}
