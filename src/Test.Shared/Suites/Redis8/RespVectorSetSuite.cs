namespace Test.Shared.Suites.Redis8
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using Test.Shared.Suites.Vectors;
    using Touchstone.Core;

    /// <summary>
    /// T-RPS for vector sets (T-VEC-60 to 65, M11D-03): the <c>V*</c> commands over RESP against the pinned Redis and
    /// the current target, in RESP2 and RESP3. The captured cases of <see cref="VectorCaptures"/> run live (FP32
    /// arguments as binary blobs, random HNSW internals masked), followed by the keyspace, command-table, and query
    /// option blocks. Built for Durable and retargeted to Memory.
    /// </summary>
    public static class RespVectorSetSuite
    {
        private const string Suite = "RespVectorSet";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            List<RedisScript> captured = new List<RedisScript>();
            foreach (VectorCaptureCase c in VectorCaptures.Cases) captured.Add(CapturedRedisScripts.Vector(c));
            int third = (captured.Count + 2) / 3;
            for (int part = 0; part < 3; part++)
            {
                int start = part * third;
                int count = Math.Min(third, captured.Count - start);
                if (count <= 0) continue;
                cases.Add(Redis8ParityKit.Scripts(Suite, "T-VEC-6" + part, "Captured vector set cases " + (start + 1) + " to " + (start + count) + " live over RESP, VALUES and FP32 forms", captured.GetRange(start, count)));
            }

            RedisScript keyspace = Redis8ParityKit.Keyspace("T-VEC-63 keyspace",
                new string[] { "VADD {k} VALUES 2 1 0 a NOQUANT SETATTR '{\"n\":1}'", "VADD {k} VALUES 2 0 1 b NOQUANT" },
                new string[] { "VCARD {k}", "VDIM {k}", "VEMB {k} a", "VGETATTR {k} a", "VISMEMBER {k} b", "VSIM {k} VALUES 2 1 0 WITHSCORES TRUTH", "VRANGE {k} - +" },
                new string[] { "VADD {k} VALUES 2 1 1 c NOQUANT", "VSETATTR {k} b '{\"n\":2}'", "VREM {k} c" }, redisCopies: false);
            cases.Add(Redis8ParityKit.KeyspaceCase(Suite, "T-VEC-63", "TYPE, OBJECT, MEMORY USAGE, COPY where Redis refuses it, RENAME, DEL, expiry, WRONGTYPE, and SCAN TYPE vectorset", keyspace, "vectorset"));

            cases.Add(Redis8ParityKit.Scripts(Suite, "T-VEC-64", "COMMAND INFO and DOCS, COMMAND LIST, and arity errors (upper-case names) for every V command",
                new RedisScript[] { Redis8ParityKit.CommandTable("T-VEC-64", "vectorset", DataTypeFamilyEnum.VectorSet) }));

            cases.Add(Redis8ParityKit.Script(Suite, "T-VEC-65", "WITHSCORES, WITHATTRIBS, COUNT, FILTER, FILTER-EF, EPSILON, TRUTH, NOTHREAD, and RESP3 shapes", @"
VADD {p}v VALUES 3 1 0 0 a NOQUANT SETATTR '{""n"":1,""s"":""x""}'
VADD {p}v VALUES 3 0 1 0 b NOQUANT SETATTR '{""n"":2,""s"":""y""}'
VADD {p}v VALUES 3 0 0 1 c NOQUANT
VADD {p}v VALUES 3 1 1 0 d NOQUANT NOTHREAD
VADD {p}v VALUES 3 1 1 0 d NOQUANT CAS
VADD {p}v VALUES 3 1 1 1 e Q8
VADD {p}v VALUES 3 1 1 1 e NOQUANT
VSIM {p}v VALUES 3 1 0.5 0 WITHSCORES TRUTH
VSIM {p}v VALUES 3 1 0.5 0 WITHSCORES WITHATTRIBS COUNT 2 TRUTH
VSIM {p}v ELE a WITHATTRIBS TRUTH
VSIM {p}v ELE a WITHATTRIBS WITHSCORES TRUTH NOTHREAD
VSIM {p}v ELE a FILTER '.n > 1' FILTER-EF 10 WITHSCORES TRUTH
VSIM {p}v ELE a FILTER '.n' TRUTH
VSIM {p}v ELE a FILTER '.s == ""x"" || .n >= 2' TRUTH
VSIM {p}v ELE a FILTER '(.n' TRUTH
VSIM {p}v ELE a FILTER-EF 0 TRUTH
VSIM {p}v ELE a EPSILON 0.5 WITHSCORES TRUTH
VSIM {p}v ELE a EPSILON 2 TRUTH
VSIM {p}v ELE a COUNT 3 EF 50 TRUTH
VSIM {p}v ELE a COUNT 0
VSIM {p}v ELE a COUNT -1
VSIM {p}v ELE zz
VSIM {p}v VALUES 2 1 0
VSIM {p}v VALUES 3 1 0
VEMB {p}v a
VEMB {p}v a RAW
VEMB {p}v zz
VGETATTR {p}v a
VGETATTR {p}v c
VSETATTR {p}v c '{""n"":3}'
VSETATTR {p}v c 'not json'
VSETATTR {p}v zz '{}'
VCARD {p}v
VDIM {p}v
@mask=max-level,vset-uid VINFO {p}v
VRANGE {p}v - +
VRANGE {p}v [b + 2
VRANGE {p}v (b -
VRANGE {p}v - + -1
VRANGE {p}v x +
VISMEMBER {p}v a
VISMEMBER {p}v zz
VREM {p}v a
VREM {p}v a
@type VRANDMEMBER {p}v
@unordered VRANDMEMBER {p}v 10
@len VRANDMEMBER {p}v -7
VRANDMEMBER {p}v 0
VRANDMEMBER {p}v x
"));
            return new TestSuiteDescriptor(Suite, "T-RPS vector sets over RESP (T-VEC-60 to 65)", cases);
        }
    }
}
