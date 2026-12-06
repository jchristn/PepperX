namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Json.IJsonEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b. <c>JSON.DEBUG MEMORY</c> sizes are PepperX's
    /// accounting estimate (a recorded deviation), so they are checked by pattern.
    /// </summary>
    internal static class JsonEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-140", "JsonGetAsync", "JSON.GET reads the root, JSONPath and legacy paths, applies INDENT/NEWLINE/SPACE, and errors on bad paths and wrong types");
            c.Reply("+OK\r\n", "JSON.SET", "teng:140:d", "$", "{\"a\":1,\"b\":[1,2.5,\"x\",null,true],\"c\":{\"d\":\"e\"}}");
            c.Reply("$47\r\n{\"a\":1,\"b\":[1,2.5,\"x\",null,true],\"c\":{\"d\":\"e\"}}\r\n", "JSON.GET", "teng:140:d");
            c.Reply("$49\r\n[{\"a\":1,\"b\":[1,2.5,\"x\",null,true],\"c\":{\"d\":\"e\"}}]\r\n", "JSON.GET", "teng:140:d", "$");
            c.Reply("$5\r\n[2.5]\r\n", "JSON.GET", "teng:140:d", "$.b[1]");
            c.Reply("$9\r\n{\"d\":\"e\"}\r\n", "JSON.GET", "teng:140:d", ".c");
            c.Reply("$3\r\n\"e\"\r\n", "JSON.GET", "teng:140:d", "c.d");
            c.Reply("$5\r\n[\"e\"]\r\n", "JSON.GET", "teng:140:d", "$..d");
            c.Reply("$2\r\n[]\r\n", "JSON.GET", "teng:140:d", "$.nope");
            c.Reply("-ERR Path does not exist\r\n", "JSON.GET", "teng:140:d", ".nope");
            c.Reply("$24\r\n[\n  {\n    \"d\": \"e\"\n  }\n]\r\n", "JSON.GET", "teng:140:d", "INDENT", "  ", "NEWLINE", "\n", "SPACE", " ", "$.c");
            c.Reply("-Error occurred at position 2, Error at position 2: expected one of the following: '<string>[,<string>,...]', '<number>', ['start:end:steps'], '*'\r\n", "JSON.GET", "teng:140:d", "$[");
            c.Reply("_\r\n", "JSON.GET", "teng:140:missing");
            c.Reply("+OK\r\n", "SET", "teng:140:s", "v");
            c.Reply("-Existing key has wrong Redis type\r\n", "JSON.GET", "teng:140:s");
            c.Reply("+ReJSON-RL\r\n", "TYPE", "teng:140:d");
            c.Reply("$3\r\nraw\r\n", "OBJECT", "ENCODING", "teng:140:d");
            cases.Add(c);

            c = new EngineCase("T-ENG-141", "JsonMGetAsync", "JSON.MGET reads one path from many keys, nil for missing keys and other types");
            c.Reply("+OK\r\n", "JSON.SET", "teng:141:a", "$", "{\"x\":1,\"y\":{\"x\":2}}");
            c.Reply("+OK\r\n", "JSON.SET", "teng:141:b", "$", "{\"x\":\"two\"}");
            c.Reply("+OK\r\n", "SET", "teng:141:s", "v");
            c.Reply("*3\r\n$5\r\n[1,2]\r\n$7\r\n[\"two\"]\r\n_\r\n", "JSON.MGET", "teng:141:a", "teng:141:b", "teng:141:missing", "$..x");
            c.Reply("*2\r\n$1\r\n1\r\n$5\r\n\"two\"\r\n", "JSON.MGET", "teng:141:a", "teng:141:b", ".x");
            c.Reply("*2\r\n$3\r\n[1]\r\n_\r\n", "JSON.MGET", "teng:141:a", "teng:141:s", "$.x");
            c.Reply("*1\r\n_\r\n", "JSON.MGET", "teng:141:a", "$[");
            cases.Add(c);

            c = new EngineCase("T-ENG-142", "JsonSetAsync", "JSON.SET creates at the root, sets members, honors NX/XX, refuses new keys off the root, and keeps the expiry");
            c.Reply("+OK\r\n", "JSON.SET", "teng:142:d", ".", "{\"a\":1}");
            c.Reply("+OK\r\n", "JSON.SET", "teng:142:d", "$.b", "[1,\"s\"]");
            c.Reply("_\r\n", "JSON.SET", "teng:142:d", "$.a", "\"one\"", "NX");
            c.Reply("+OK\r\n", "JSON.SET", "teng:142:d", "$.a", "\"one\"", "XX");
            c.Reply("_\r\n", "JSON.SET", "teng:142:d", "$.z", "0", "XX");
            c.Reply("+OK\r\n", "JSON.SET", "teng:142:d", "$.b[0]", "10");
            c.Reply("$24\r\n{\"a\":\"one\",\"b\":[10,\"s\"]}\r\n", "JSON.GET", "teng:142:d");
            c.Reply("-ERR new objects must be created at the root\r\n", "JSON.SET", "teng:142:n", "$.a", "1");
            c.Reply("-key must be a string at line 1 column 2\r\n", "JSON.SET", "teng:142:d", "$", "{bad");
            c.Reply("_\r\n", "JSON.SET", "teng:142:d", "$.x.y", "1");
            c.Reply(":1\r\n", "EXPIRE", "teng:142:d", "1000");
            c.Reply("+OK\r\n", "JSON.SET", "teng:142:d", "$", "\"replaced\"");
            c.Pattern(":(99\\d|1000)\\r\\n", "TTL", "teng:142:d");
            c.Reply("+OK\r\n", "SET", "teng:142:s", "v");
            c.Reply("-Existing key has wrong Redis type\r\n", "JSON.SET", "teng:142:s", "$", "1");
            c.Reply("+ReJSON-RL\r\n", "TYPE", "teng:142:d");
            c.Reply("*2\r\n$1\r\n0\r\n*1\r\n$10\r\nteng:142:d\r\n", "SCAN", "0", "MATCH", "teng:142:*", "TYPE", "ReJSON-RL", "COUNT", "100000");
            cases.Add(c);

            c = new EngineCase("T-ENG-143", "JsonMergeAsync", "JSON.MERGE applies RFC 7396 merges (null deletes), creates at the root, and merges at paths");
            c.Reply("+OK\r\n", "JSON.MERGE", "teng:143:d", "$", "{\"a\":1,\"b\":{\"c\":2,\"d\":3}}");
            c.Reply("+OK\r\n", "JSON.MERGE", "teng:143:d", "$", "{\"b\":{\"c\":null,\"e\":[1]},\"f\":\"g\"}");
            c.Reply("$35\r\n{\"a\":1,\"b\":{\"d\":3,\"e\":[1]},\"f\":\"g\"}\r\n", "JSON.GET", "teng:143:d");
            c.Reply("+OK\r\n", "JSON.MERGE", "teng:143:d", "$.b", "{\"d\":4}");
            c.Reply("+OK\r\n", "JSON.MERGE", "teng:143:d", "$..d", "5");
            c.Reply("$35\r\n{\"a\":1,\"b\":{\"d\":5,\"e\":[1]},\"f\":\"g\"}\r\n", "JSON.GET", "teng:143:d");
            c.Reply("+OK\r\n", "JSON.MERGE", "teng:143:d", "$", "null");
            c.Reply(":1\r\n", "EXISTS", "teng:143:d");
            c.Reply("-ERR new objects must be created at the root\r\n", "JSON.MERGE", "teng:143:n", "$.a", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-144", "JsonMSetAsync", "JSON.MSET sets several keys and paths atomically and fails whole on a bad triplet");
            c.Reply("+OK\r\n", "JSON.MSET", "teng:144:a", "$", "{\"x\":1}", "teng:144:b", "$", "[1]");
            c.Reply("+OK\r\n", "JSON.MSET", "teng:144:a", "$.y", "\"z\"", "teng:144:b", "$", "\"s\"", "teng:144:a", "$.x", "3");
            c.Reply("-ERR new objects must be created at the root\r\n", "JSON.MSET", "teng:144:a", "$", "{\"x\":1}", "teng:144:n", "$", "1", "teng:144:n", "$.y", "\"z\"");
            c.Reply("$15\r\n{\"x\":3,\"y\":\"z\"}\r\n", "JSON.GET", "teng:144:a");
            c.Reply("$3\r\n\"s\"\r\n", "JSON.GET", "teng:144:b");
            c.Reply("-ERR new objects must be created at the root\r\n", "JSON.MSET", "teng:144:a", "$.x", "2", "teng:144:c", "$.q", "1");
            c.Reply("$15\r\n{\"x\":3,\"y\":\"z\"}\r\n", "JSON.GET", "teng:144:a");
            c.Reply(":0\r\n", "EXISTS", "teng:144:c");
            c.Reply("-ERR wrong number of arguments for 'json.mset' command\r\n", "JSON.MSET", "teng:144:a", "$.x");
            cases.Add(c);

            c = new EngineCase("T-ENG-145", "JsonDelAsync", "JSON.DEL and JSON.FORGET remove matches, the root removes the key, and generic DEL, COPY and RENAME handle documents");
            c.Reply("+OK\r\n", "JSON.SET", "teng:145:d", "$", "{\"a\":1,\"b\":{\"a\":2},\"c\":[1,2,3]}");
            c.Reply(":2\r\n", "JSON.DEL", "teng:145:d", "$..a");
            c.Reply(":1\r\n", "JSON.FORGET", "teng:145:d", "$.c[1]");
            c.Reply(":0\r\n", "JSON.DEL", "teng:145:d", "$.nope");
            c.Reply("$18\r\n{\"c\":[1,3],\"b\":{}}\r\n", "JSON.GET", "teng:145:d");
            c.Reply(":1\r\n", "COPY", "teng:145:d", "teng:145:e");
            c.Reply(":1\r\n", "JSON.DEL", "teng:145:e", "$.c");
            c.Reply("$18\r\n{\"c\":[1,3],\"b\":{}}\r\n", "JSON.GET", "teng:145:d");
            c.Reply("$8\r\n{\"b\":{}}\r\n", "JSON.GET", "teng:145:e");
            c.Reply("+OK\r\n", "RENAME", "teng:145:e", "teng:145:f");
            c.Reply("$8\r\n{\"b\":{}}\r\n", "JSON.GET", "teng:145:f");
            c.Reply(":1\r\n", "JSON.DEL", "teng:145:d");
            c.Reply(":0\r\n", "EXISTS", "teng:145:d");
            c.Reply(":0\r\n", "JSON.DEL", "teng:145:missing");
            c.Reply(":1\r\n", "DEL", "teng:145:f");
            c.Reply(":0\r\n", "EXISTS", "teng:145:f");
            cases.Add(c);

            c = new EngineCase("T-ENG-146", "JsonTypeAsync", "JSON.TYPE names each match's type");
            c.Reply("+OK\r\n", "JSON.SET", "teng:146:d", "$", "{\"o\":{},\"a\":[],\"s\":\"\",\"i\":1,\"n\":1.5,\"b\":false,\"z\":null}");
            c.Reply("*1\r\n$6\r\nobject\r\n", "JSON.TYPE", "teng:146:d");
            c.Reply("*1\r\n*7\r\n$6\r\nobject\r\n$5\r\narray\r\n$6\r\nstring\r\n$7\r\ninteger\r\n$6\r\nnumber\r\n$7\r\nboolean\r\n$4\r\nnull\r\n", "JSON.TYPE", "teng:146:d", "$.*");
            c.Reply("*1\r\n$6\r\nnumber\r\n", "JSON.TYPE", "teng:146:d", ".n");
            c.Reply("*1\r\n*0\r\n", "JSON.TYPE", "teng:146:d", "$.nope");
            c.Reply("*1\r\n_\r\n", "JSON.TYPE", "teng:146:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-147", "JsonNumberAsync", "JSON.NUMINCRBY and JSON.NUMMULTBY change numbers, keep integers integral, and reply per path or legacy");
            c.Reply("+OK\r\n", "JSON.SET", "teng:147:d", "$", "{\"a\":1,\"b\":{\"a\":2.5},\"s\":\"x\"}");
            c.Reply("*2\r\n:3\r\n,4.5\r\n", "JSON.NUMINCRBY", "teng:147:d", "$..a", "2");
            c.Reply("*1\r\n,3.5\r\n", "JSON.NUMINCRBY", "teng:147:d", ".a", "0.5");
            c.Reply("*1\r\n,9\r\n", "JSON.NUMMULTBY", "teng:147:d", "$.b.a", "2");
            c.Reply("*1\r\n_\r\n", "JSON.NUMINCRBY", "teng:147:d", "$.s", "1");
            c.Reply("*1\r\n_\r\n", "JSON.NUMINCRBY", "teng:147:d", ".s", "1");
            c.Reply("-ERR expected value at line 1 column 1\r\n", "JSON.NUMINCRBY", "teng:147:d", "$.a", "x");
            c.Reply("$31\r\n{\"a\":3.5,\"b\":{\"a\":9.0},\"s\":\"x\"}\r\n", "JSON.GET", "teng:147:d");
            c.Reply("-ERR could not perform this operation on a key that doesn't exist\r\n", "JSON.NUMINCRBY", "teng:147:missing", "$", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-148", "JsonToggleAsync", "JSON.TOGGLE flips booleans and replies per path");
            c.Reply("+OK\r\n", "JSON.SET", "teng:148:d", "$", "{\"a\":true,\"b\":{\"a\":false},\"c\":1}");
            c.Reply("*2\r\n:0\r\n:1\r\n", "JSON.TOGGLE", "teng:148:d", "$..a");
            c.Reply("$4\r\ntrue\r\n", "JSON.TOGGLE", "teng:148:d", ".a");
            c.Reply("*1\r\n_\r\n", "JSON.TOGGLE", "teng:148:d", "$.c");
            c.Reply("-ERR Path does not exist or not a bool\r\n", "JSON.TOGGLE", "teng:148:d", ".c");
            c.Reply("$31\r\n{\"a\":true,\"b\":{\"a\":true},\"c\":1}\r\n", "JSON.GET", "teng:148:d");
            cases.Add(c);

            c = new EngineCase("T-ENG-149", "JsonStrAppendAsync", "JSON.STRAPPEND appends to strings and replies with new lengths");
            c.Reply("+OK\r\n", "JSON.SET", "teng:149:d", "$", "{\"a\":\"x\",\"b\":{\"a\":\"yy\"},\"c\":1}");
            c.Reply("*2\r\n:2\r\n:3\r\n", "JSON.STRAPPEND", "teng:149:d", "$..a", "\"z\"");
            c.Reply("-ERR Path does not exist or not a string\r\n", "JSON.STRAPPEND", "teng:149:d", "\"!\"");
            c.Reply(":3\r\n", "JSON.STRAPPEND", "teng:149:d", ".a", "\"q\"");
            c.Reply("*1\r\n_\r\n", "JSON.STRAPPEND", "teng:149:d", "$.c", "\"q\"");
            c.Reply("-ERR expected value at line 1 column 1\r\n", "JSON.STRAPPEND", "teng:149:d", "$.a", "q");
            c.Reply("$33\r\n{\"a\":\"xzq\",\"b\":{\"a\":\"yyz\"},\"c\":1}\r\n", "JSON.GET", "teng:149:d");
            cases.Add(c);

            c = new EngineCase("T-ENG-150", "JsonStrLenAsync", "JSON.STRLEN measures strings per path");
            c.Reply("+OK\r\n", "JSON.SET", "teng:150:d", "$", "{\"a\":\"abc\",\"b\":{\"a\":\"\u00E9\"},\"c\":1}");
            c.Reply("*2\r\n:3\r\n:2\r\n", "JSON.STRLEN", "teng:150:d", "$..a");
            c.Reply(":3\r\n", "JSON.STRLEN", "teng:150:d", ".a");
            c.Reply("*1\r\n_\r\n", "JSON.STRLEN", "teng:150:d", "$.c");
            c.Reply("-ERR could not perform this operation on a key that doesn't exist\r\n", "JSON.STRLEN", "teng:150:missing", "$");
            cases.Add(c);

            c = new EngineCase("T-ENG-151", "JsonArrAppendAsync", "JSON.ARRAPPEND appends values and replies with new lengths");
            c.Reply("+OK\r\n", "JSON.SET", "teng:151:d", "$", "{\"a\":[1],\"b\":{\"a\":[]},\"c\":1}");
            c.Reply("*2\r\n:3\r\n:2\r\n", "JSON.ARRAPPEND", "teng:151:d", "$..a", "2", "\"x\"");
            c.Reply(":4\r\n", "JSON.ARRAPPEND", "teng:151:d", ".a", "null");
            c.Reply("*1\r\n_\r\n", "JSON.ARRAPPEND", "teng:151:d", "$.c", "1");
            c.Reply("$44\r\n{\"a\":[1,2,\"x\",null],\"b\":{\"a\":[2,\"x\"]},\"c\":1}\r\n", "JSON.GET", "teng:151:d");
            c.Reply("-ERR could not perform this operation on a key that doesn't exist\r\n", "JSON.ARRAPPEND", "teng:151:missing", "$", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-152", "JsonArrIndexAsync", "JSON.ARRINDEX finds a scalar with optional start and stop");
            c.Reply("+OK\r\n", "JSON.SET", "teng:152:d", "$", "{\"a\":[1,2,3,2],\"b\":\"x\"}");
            c.Reply("*1\r\n:1\r\n", "JSON.ARRINDEX", "teng:152:d", "$.a", "2");
            c.Reply("*1\r\n:3\r\n", "JSON.ARRINDEX", "teng:152:d", "$.a", "2", "2");
            c.Reply("*1\r\n:-1\r\n", "JSON.ARRINDEX", "teng:152:d", "$.a", "2", "0", "1");
            c.Reply(":-1\r\n", "JSON.ARRINDEX", "teng:152:d", ".a", "9");
            c.Reply("*1\r\n_\r\n", "JSON.ARRINDEX", "teng:152:d", "$.b", "1");
            cases.Add(c);

            c = new EngineCase("T-ENG-153", "JsonArrInsertAsync", "JSON.ARRINSERT inserts before an index, negative from the end, and rejects out-of-range indexes");
            c.Reply("+OK\r\n", "JSON.SET", "teng:153:d", "$", "{\"a\":[1,2]}");
            c.Reply("*1\r\n:3\r\n", "JSON.ARRINSERT", "teng:153:d", "$.a", "0", "0");
            c.Reply("*1\r\n:4\r\n", "JSON.ARRINSERT", "teng:153:d", "$.a", "-1", "\"x\"");
            c.Reply(":5\r\n", "JSON.ARRINSERT", "teng:153:d", ".a", "4", "9");
            c.Reply("-ERR index out of bounds\r\n", "JSON.ARRINSERT", "teng:153:d", "$.a", "99", "1");
            c.Reply("$19\r\n{\"a\":[0,1,\"x\",2,9]}\r\n", "JSON.GET", "teng:153:d");
            cases.Add(c);

            c = new EngineCase("T-ENG-154", "JsonArrLenAsync", "JSON.ARRLEN measures arrays per path");
            c.Reply("+OK\r\n", "JSON.SET", "teng:154:d", "$", "{\"a\":[1,2],\"b\":{\"a\":[]},\"c\":1}");
            c.Reply("*2\r\n:2\r\n:0\r\n", "JSON.ARRLEN", "teng:154:d", "$..a");
            c.Reply(":2\r\n", "JSON.ARRLEN", "teng:154:d", ".a");
            c.Reply("*1\r\n_\r\n", "JSON.ARRLEN", "teng:154:d", "$.c");
            c.Reply("-ERR could not perform this operation on a key that doesn't exist\r\n", "JSON.ARRLEN", "teng:154:missing", "$");
            cases.Add(c);

            c = new EngineCase("T-ENG-155", "JsonArrPopAsync", "JSON.ARRPOP removes and returns elements by index");
            c.Reply("+OK\r\n", "JSON.SET", "teng:155:d", "$", "{\"a\":[1,{\"x\":2},\"three\"],\"e\":[]}");
            c.Reply("*1\r\n$7\r\n\"three\"\r\n", "JSON.ARRPOP", "teng:155:d", "$.a");
            c.Reply("*1\r\n$1\r\n1\r\n", "JSON.ARRPOP", "teng:155:d", "$.a", "0");
            c.Reply("$7\r\n{\"x\":2}\r\n", "JSON.ARRPOP", "teng:155:d", ".a");
            c.Reply("*1\r\n_\r\n", "JSON.ARRPOP", "teng:155:d", "$.e");
            c.Reply("_\r\n", "JSON.ARRPOP", "teng:155:d", ".e");
            c.Reply("$15\r\n{\"a\":[],\"e\":[]}\r\n", "JSON.GET", "teng:155:d");
            cases.Add(c);

            c = new EngineCase("T-ENG-156", "JsonArrTrimAsync", "JSON.ARRTRIM keeps an inclusive range");
            c.Reply("+OK\r\n", "JSON.SET", "teng:156:d", "$", "{\"a\":[0,1,2,3,4,5]}");
            c.Reply("*1\r\n:4\r\n", "JSON.ARRTRIM", "teng:156:d", "$.a", "1", "-2");
            c.Reply(":1\r\n", "JSON.ARRTRIM", "teng:156:d", ".a", "1", "1");
            c.Reply("$9\r\n{\"a\":[2]}\r\n", "JSON.GET", "teng:156:d");
            c.Reply("*1\r\n:0\r\n", "JSON.ARRTRIM", "teng:156:d", "$.a", "5", "9");
            c.Reply("$8\r\n{\"a\":[]}\r\n", "JSON.GET", "teng:156:d");
            cases.Add(c);

            c = new EngineCase("T-ENG-157", "JsonObjKeysAsync", "JSON.OBJKEYS lists keys in document order per path");
            c.Reply("+OK\r\n", "JSON.SET", "teng:157:d", "$", "{\"z\":1,\"a\":{\"q\":1,\"b\":2},\"s\":\"x\"}");
            c.Reply("*3\r\n$1\r\nz\r\n$1\r\na\r\n$1\r\ns\r\n", "JSON.OBJKEYS", "teng:157:d");
            c.Reply("*1\r\n*2\r\n$1\r\nq\r\n$1\r\nb\r\n", "JSON.OBJKEYS", "teng:157:d", "$..a");
            c.Reply("*1\r\n_\r\n", "JSON.OBJKEYS", "teng:157:d", "$.s");
            c.Reply("_\r\n", "JSON.OBJKEYS", "teng:157:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-158", "JsonObjLenAsync", "JSON.OBJLEN counts members per path");
            c.Reply("+OK\r\n", "JSON.SET", "teng:158:d", "$", "{\"z\":1,\"a\":{\"q\":1,\"b\":2},\"s\":\"x\"}");
            c.Reply(":3\r\n", "JSON.OBJLEN", "teng:158:d");
            c.Reply("*1\r\n:2\r\n", "JSON.OBJLEN", "teng:158:d", "$..a");
            c.Reply("*1\r\n_\r\n", "JSON.OBJLEN", "teng:158:d", "$.s");
            c.Reply("-ERR Path does not exist or not an object\r\n", "JSON.OBJLEN", "teng:158:missing", "$");
            cases.Add(c);

            c = new EngineCase("T-ENG-159", "JsonClearAsync", "JSON.CLEAR empties containers and zeroes numbers");
            c.Reply("+OK\r\n", "JSON.SET", "teng:159:d", "$", "{\"a\":[1,2],\"b\":{\"c\":1},\"n\":5,\"s\":\"x\"}");
            c.Reply(":3\r\n", "JSON.CLEAR", "teng:159:d", "$.*");
            c.Reply("$29\r\n{\"a\":[],\"b\":{},\"n\":0,\"s\":\"x\"}\r\n", "JSON.GET", "teng:159:d");
            c.Reply(":1\r\n", "JSON.CLEAR", "teng:159:d");
            c.Reply("$2\r\n{}\r\n", "JSON.GET", "teng:159:d");
            c.Reply("-ERR could not perform this operation on a key that doesn't exist\r\n", "JSON.CLEAR", "teng:159:missing");
            cases.Add(c);

            c = new EngineCase("T-ENG-160", "JsonDebugMemoryAsync", "JSON.DEBUG MEMORY reports a size per path (PepperX's estimate), HELP lists subcommands");
            c.Reply("+OK\r\n", "JSON.SET", "teng:160:d", "$", "{\"a\":[1,2],\"s\":\"x\"}");
            c.Reply("*2\r\n$42\r\nMEMORY <key> [path] - reports memory usage\r\n$34\r\nHELP                - this message\r\n", "JSON.DEBUG", "HELP");
            c.Reply(":0\r\n", "JSON.DEBUG", "MEMORY", "teng:160:missing");
            c.Pattern(":[1-9]\\d*\\r\\n", "JSON.DEBUG", "MEMORY", "teng:160:d");
            c.Pattern("\\*1\\r\\n:[1-9]\\d*\\r\\n", "JSON.DEBUG", "MEMORY", "teng:160:d", "$.a");
            cases.Add(c);

            c = new EngineCase("T-ENG-161", "JsonRespAsync", "JSON.RESP renders documents as RESP structures");
            c.Reply("+OK\r\n", "JSON.SET", "teng:161:d", "$", "{\"a\":[1,2.5,\"x\",null,true],\"o\":{\"k\":\"v\"}}");
            c.Reply("*5\r\n+{\r\n$1\r\na\r\n*6\r\n+[\r\n:1\r\n,2.5\r\n$1\r\nx\r\n_\r\n+true\r\n$1\r\no\r\n*3\r\n+{\r\n$1\r\nk\r\n$1\r\nv\r\n", "JSON.RESP", "teng:161:d");
            c.Reply("*1\r\n*6\r\n+[\r\n:1\r\n,2.5\r\n$1\r\nx\r\n_\r\n+true\r\n", "JSON.RESP", "teng:161:d", "$.a");
            c.Reply("*3\r\n+{\r\n$1\r\nk\r\n$1\r\nv\r\n", "JSON.RESP", "teng:161:d", ".o");
            c.Reply("_\r\n", "JSON.RESP", "teng:161:missing");
            cases.Add(c);
        }
    }
}
