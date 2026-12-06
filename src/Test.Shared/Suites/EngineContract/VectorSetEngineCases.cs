namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Vectors.IVectorSetEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:VEC-nn:&lt;name&gt;</c>), rechecked by T-ENG-000b. Ids are <c>T-ENG-VEC-nn</c>, numbered
    /// within the family so they never collide with the numeric ids of other families. Vectors are chosen so every reply is exact:
    /// <c>NOQUANT</c> unit and axis vectors, and patterns where Redis draws random HNSW levels.
    /// </summary>
    internal static class VectorSetEngineCases
    {
        private const string WrongType = "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";

        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-VEC-01", "VectorAddAsync", "VADD adds and updates elements and refuses mismatches, bad arity, and another type");
            c.Reply("#t\r\n", "VADD", "teng:VEC-01:v", "VALUES", "3", "1", "0", "0", "a");
            c.Reply("#t\r\n", "VADD", "teng:VEC-01:v", "VALUES", "3", "0", "1", "0", "b", "SETATTR", "{\"x\":1}");
            c.Reply("#f\r\n", "VADD", "teng:VEC-01:v", "VALUES", "3", "0", "0", "1", "a");
            c.Reply(":2\r\n", "VCARD", "teng:VEC-01:v");
            c.Reply("-ERR Vector dimension mismatch - got 2 but set has 3\r\n", "VADD", "teng:VEC-01:v", "VALUES", "2", "1", "0", "c");
            c.Reply("-ERR asked quantization mismatch with existing vector set\r\n", "VADD", "teng:VEC-01:v", "VALUES", "3", "1", "0", "0", "c", "NOQUANT");
            c.Reply("-ERR wrong number of arguments for 'VADD' command\r\n", "vadd", "teng:VEC-01:v", "VALUES", "3");
            c.Reply("#t\r\n", "VADD", "teng:VEC-01:n", "VALUES", "2", "1", "1", "e", "NOQUANT", "M", "8", "EF", "50", "CAS");
            c.Reply("+OK\r\n", "SET", "teng:VEC-01:x", "v");
            c.Reply(WrongType, "VADD", "teng:VEC-01:x", "VALUES", "3", "1", "0", "0", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-02", "VectorSimilarityAsync", "VSIM ranks by cosine similarity with scores, counts, and attributes; empty when missing");
            c.Reply("#t\r\n", "VADD", "teng:VEC-02:v", "VALUES", "3", "1", "0", "0", "a", "NOQUANT", "SETATTR", "{\"n\":1}");
            c.Reply("#t\r\n", "VADD", "teng:VEC-02:v", "VALUES", "3", "0", "1", "0", "b", "NOQUANT");
            c.Reply("#t\r\n", "VADD", "teng:VEC-02:v", "VALUES", "3", "-1", "0", "0", "c", "NOQUANT");
            c.Reply("%3\r\n$1\r\na\r\n,1\r\n$1\r\nb\r\n,0.5\r\n$1\r\nc\r\n,0\r\n", "VSIM", "teng:VEC-02:v", "VALUES", "3", "1", "0", "0", "WITHSCORES");
            c.Reply("*2\r\n$1\r\na\r\n$1\r\nb\r\n", "VSIM", "teng:VEC-02:v", "ELE", "a", "COUNT", "2");
            c.Reply("%1\r\n$1\r\na\r\n*2\r\n,1\r\n$7\r\n{\"n\":1}\r\n", "VSIM", "teng:VEC-02:v", "VALUES", "3", "1", "0", "0", "WITHSCORES", "WITHATTRIBS", "COUNT", "1", "TRUTH");
            c.Reply("*1\r\n$1\r\na\r\n", "VSIM", "teng:VEC-02:v", "VALUES", "3", "1", "0", "0", "FILTER", ".n == 1");
            c.Reply("-ERR element not found in set\r\n", "VSIM", "teng:VEC-02:v", "ELE", "zz");
            c.Reply("*0\r\n", "VSIM", "teng:VEC-02:missing", "VALUES", "3", "1", "0", "0");
            c.Reply("+OK\r\n", "SET", "teng:VEC-02:x", "v");
            c.Reply(WrongType, "VSIM", "teng:VEC-02:x", "VALUES", "3", "1", "0", "0");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-03", "VectorRemoveAsync", "VREM removes elements and deletes the key with the last one");
            c.Reply("#t\r\n", "VADD", "teng:VEC-03:v", "VALUES", "2", "1", "0", "a");
            c.Reply("#t\r\n", "VADD", "teng:VEC-03:v", "VALUES", "2", "0", "1", "b");
            c.Reply("#t\r\n", "VREM", "teng:VEC-03:v", "a");
            c.Reply("#f\r\n", "VREM", "teng:VEC-03:v", "a");
            c.Reply(":1\r\n", "VCARD", "teng:VEC-03:v");
            c.Reply("#t\r\n", "VREM", "teng:VEC-03:v", "b");
            c.Reply(":0\r\n", "EXISTS", "teng:VEC-03:v");
            c.Reply("#f\r\n", "VREM", "teng:VEC-03:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:VEC-03:x", "v");
            c.Reply(WrongType, "VREM", "teng:VEC-03:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-04", "VectorCardinalityAsync", "VCARD counts elements, 0 when missing");
            c.Reply("#t\r\n", "VADD", "teng:VEC-04:v", "VALUES", "2", "1", "0", "a");
            c.Reply("#t\r\n", "VADD", "teng:VEC-04:v", "VALUES", "2", "0", "1", "b");
            c.Reply(":2\r\n", "VCARD", "teng:VEC-04:v");
            c.Reply(":0\r\n", "VCARD", "teng:VEC-04:missing");
            c.Reply("+OK\r\n", "SET", "teng:VEC-04:x", "v");
            c.Reply(WrongType, "VCARD", "teng:VEC-04:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-05", "VectorDimensionAsync", "VDIM reports the stored dimension (the reduced one with REDUCE) and errors when missing");
            c.Reply("#t\r\n", "VADD", "teng:VEC-05:v", "VALUES", "3", "1", "0", "0", "a");
            c.Reply(":3\r\n", "VDIM", "teng:VEC-05:v");
            c.Reply("#t\r\n", "VADD", "teng:VEC-05:r", "REDUCE", "2", "VALUES", "4", "1", "0", "0", "0", "a");
            c.Reply(":2\r\n", "VDIM", "teng:VEC-05:r");
            c.Reply("-ERR key does not exist\r\n", "VDIM", "teng:VEC-05:missing");
            c.Reply("+OK\r\n", "SET", "teng:VEC-05:x", "v");
            c.Reply(WrongType, "VDIM", "teng:VEC-05:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-06", "VectorEmbeddingAsync", "VEMB returns the stored vector, RAW its stored form, nil when missing");
            c.Reply("#t\r\n", "VADD", "teng:VEC-06:v", "VALUES", "3", "0", "2", "0", "a", "NOQUANT");
            c.Reply("*3\r\n,0\r\n,2\r\n,0\r\n", "VEMB", "teng:VEC-06:v", "a");
            c.Reply("#t\r\n", "VADD", "teng:VEC-06:q", "VALUES", "3", "1", "0", "0", "a");
            c.Reply("*3\r\n,1\r\n,0\r\n,0\r\n", "VEMB", "teng:VEC-06:q", "a");
            c.Reply("*4\r\n+int8\r\n$3\r\n\u007f\0\0\r\n,1\r\n,1\r\n", "VEMB", "teng:VEC-06:q", "a", "RAW");
            c.Reply("_\r\n", "VEMB", "teng:VEC-06:q", "zz");
            c.Reply("_\r\n", "VEMB", "teng:VEC-06:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:VEC-06:x", "v");
            c.Reply(WrongType, "VEMB", "teng:VEC-06:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-07", "VectorGetAttributeAsync", "VGETATTR returns the JSON attributes, nil when absent");
            c.Reply("#t\r\n", "VADD", "teng:VEC-07:v", "VALUES", "2", "1", "0", "a", "SETATTR", "{\"year\":1999}");
            c.Reply("#t\r\n", "VADD", "teng:VEC-07:v", "VALUES", "2", "0", "1", "b");
            c.Reply("$13\r\n{\"year\":1999}\r\n", "VGETATTR", "teng:VEC-07:v", "a");
            c.Reply("_\r\n", "VGETATTR", "teng:VEC-07:v", "b");
            c.Reply("_\r\n", "VGETATTR", "teng:VEC-07:v", "zz");
            c.Reply("_\r\n", "VGETATTR", "teng:VEC-07:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:VEC-07:x", "v");
            c.Reply(WrongType, "VGETATTR", "teng:VEC-07:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-08", "VectorSetAttributeAsync", "VSETATTR replaces or removes attributes of existing elements only");
            c.Reply("#t\r\n", "VADD", "teng:VEC-08:v", "VALUES", "2", "1", "0", "a");
            c.Reply("#t\r\n", "VSETATTR", "teng:VEC-08:v", "a", "{\"y\":2}");
            c.Reply("$7\r\n{\"y\":2}\r\n", "VGETATTR", "teng:VEC-08:v", "a");
            c.Reply("#t\r\n", "VSETATTR", "teng:VEC-08:v", "a", "");
            c.Reply("_\r\n", "VGETATTR", "teng:VEC-08:v", "a");
            c.Reply("#f\r\n", "VSETATTR", "teng:VEC-08:v", "zz", "{}");
            c.Reply("#f\r\n", "VSETATTR", "teng:VEC-08:missing", "a", "{}");
            c.Reply(":0\r\n", "EXISTS", "teng:VEC-08:missing");
            c.Reply("+OK\r\n", "SET", "teng:VEC-08:x", "v");
            c.Reply(WrongType, "VSETATTR", "teng:VEC-08:x", "a", "{}");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-09", "VectorInfoAsync", "VINFO reports the set's parameters in Redis's order, nil when missing");
            c.Reply("#t\r\n", "VADD", "teng:VEC-09:v", "VALUES", "3", "1", "0", "0", "a", "NOQUANT", "SETATTR", "{}");
            c.Reply("#t\r\n", "VADD", "teng:VEC-09:v", "VALUES", "3", "0", "1", "0", "b", "NOQUANT");
            c.Pattern("%9\\r\\n\\+quant-type\\r\\n\\+f32\\r\\n\\+hnsw-m\\r\\n:16\\r\\n\\+vector-dim\\r\\n:3\\r\\n\\+projection-input-dim\\r\\n:0\\r\\n"
                + "\\+size\\r\\n:2\\r\\n\\+max-level\\r\\n:\\d+\\r\\n\\+attributes-count\\r\\n:1\\r\\n\\+vset-uid\\r\\n:\\d+\\r\\n\\+hnsw-max-node-uid\\r\\n:2\\r\\n",
                "VINFO", "teng:VEC-09:v");
            c.Reply("_\r\n", "VINFO", "teng:VEC-09:missing");
            c.Reply("+OK\r\n", "SET", "teng:VEC-09:x", "v");
            c.Reply(WrongType, "VINFO", "teng:VEC-09:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-10", "VectorLinksAsync", "VLINKS lists each level's neighbors from the top level down, nil when missing");
            c.Reply("#t\r\n", "VADD", "teng:VEC-10:v", "VALUES", "2", "1", "0", "a", "NOQUANT");
            c.Reply("#t\r\n", "VADD", "teng:VEC-10:v", "VALUES", "2", "0", "1", "b", "NOQUANT");
            c.Pattern("\\*[1-9]\\d*\\r\\n(?:\\*0\\r\\n|\\*1\\r\\n\\$1\\r\\nb\\r\\n)*\\*1\\r\\n\\$1\\r\\nb\\r\\n", "VLINKS", "teng:VEC-10:v", "a");
            c.Pattern("\\*[1-9]\\d*\\r\\n(?:%0\\r\\n|%1\\r\\n\\$1\\r\\nb\\r\\n,0\\.5\\r\\n)*%1\\r\\n\\$1\\r\\nb\\r\\n,0\\.5\\r\\n", "VLINKS", "teng:VEC-10:v", "a", "WITHSCORES");
            c.Reply("_\r\n", "VLINKS", "teng:VEC-10:v", "zz");
            c.Reply("_\r\n", "VLINKS", "teng:VEC-10:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:VEC-10:x", "v");
            c.Reply(WrongType, "VLINKS", "teng:VEC-10:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-11", "VectorRandomMemberAsync", "VRANDMEMBER picks one, distinct, or repeated elements");
            c.Reply("#t\r\n", "VADD", "teng:VEC-11:v", "VALUES", "2", "1", "0", "a");
            c.Reply("$1\r\na\r\n", "VRANDMEMBER", "teng:VEC-11:v");
            c.Reply("*1\r\n$1\r\na\r\n", "VRANDMEMBER", "teng:VEC-11:v", "3");
            c.Reply("*3\r\n$1\r\na\r\n$1\r\na\r\n$1\r\na\r\n", "VRANDMEMBER", "teng:VEC-11:v", "-3");
            c.Reply("*0\r\n", "VRANDMEMBER", "teng:VEC-11:v", "0");
            c.Reply("_\r\n", "VRANDMEMBER", "teng:VEC-11:missing");
            c.Reply("*0\r\n", "VRANDMEMBER", "teng:VEC-11:missing", "2");
            c.Reply("+OK\r\n", "SET", "teng:VEC-11:x", "v");
            c.Reply(WrongType, "VRANDMEMBER", "teng:VEC-11:x");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-12", "VectorIsMemberAsync", "VISMEMBER reports membership, false when missing");
            c.Reply("#t\r\n", "VADD", "teng:VEC-12:v", "VALUES", "2", "1", "0", "a");
            c.Reply("#t\r\n", "VISMEMBER", "teng:VEC-12:v", "a");
            c.Reply("#f\r\n", "VISMEMBER", "teng:VEC-12:v", "zz");
            c.Reply("#f\r\n", "VISMEMBER", "teng:VEC-12:missing", "a");
            c.Reply("+OK\r\n", "SET", "teng:VEC-12:x", "v");
            c.Reply(WrongType, "VISMEMBER", "teng:VEC-12:x", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-VEC-13", "VectorRangeAsync", "VRANGE lists elements in byte order between inclusive or exclusive bounds, with a count");
            c.Reply("#t\r\n", "VADD", "teng:VEC-13:v", "VALUES", "2", "1", "0", "c");
            c.Reply("#t\r\n", "VADD", "teng:VEC-13:v", "VALUES", "2", "0", "1", "a");
            c.Reply("#t\r\n", "VADD", "teng:VEC-13:v", "VALUES", "2", "1", "1", "b");
            c.Reply("*3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", "VRANGE", "teng:VEC-13:v", "-", "+");
            c.Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "VRANGE", "teng:VEC-13:v", "[b", "+");
            c.Reply("*1\r\n$1\r\nb\r\n", "VRANGE", "teng:VEC-13:v", "(a", "(c");
            c.Reply("*1\r\n$1\r\na\r\n", "VRANGE", "teng:VEC-13:v", "-", "+", "1");
            c.Reply("*0\r\n", "VRANGE", "teng:VEC-13:v", "-", "+", "0");
            c.Reply("*0\r\n", "VRANGE", "teng:VEC-13:missing", "-", "+");
            c.Reply("+OK\r\n", "SET", "teng:VEC-13:x", "v");
            c.Reply(WrongType, "VRANGE", "teng:VEC-13:x", "-", "+");
            cases.Add(c);
        }
    }
}
