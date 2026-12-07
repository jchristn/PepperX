namespace Test.Shared.Suites.Redis8
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-RPS for JSON (T-JSN-115 to 120, M11A-03): the JSON commands over RESP against the pinned Redis and the
    /// current target, in RESP2 and RESP3. The captured Redis blocks of <see cref="JsonSuite"/> run live over RESP
    /// (the running Redis is the oracle), followed by the keyspace, command-table, and formatting blocks. Built for
    /// Durable and retargeted to Memory.
    /// </summary>
    public static class RespJsonSuite
    {
        private const string Suite = "RespJson";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            Dictionary<string, List<JsonSuite.Vector>> blocks = new Dictionary<string, List<JsonSuite.Vector>>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            foreach (JsonSuite.Vector v in JsonSuite.LoadVectors())
            {
                List<JsonSuite.Vector>? list;
                if (!blocks.TryGetValue(v.Id, out list))
                {
                    list = new List<JsonSuite.Vector>();
                    blocks[v.Id] = list;
                    order.Add(v.Id);
                }
                list.Add(v);
            }

            // T-JSN-115 to 117: every captured block, live, in three parts.
            int third = (order.Count + 2) / 3;
            for (int part = 0; part < 3; part++)
            {
                List<RedisScript> scripts = new List<RedisScript>();
                for (int i = part * third; i < Math.Min(order.Count, (part + 1) * third); i++) scripts.Add(CapturedRedisScripts.Json(order[i], blocks[order[i]]));
                string first = order[Math.Min(order.Count - 1, part * third)];
                string last = order[Math.Min(order.Count, (part + 1) * third) - 1];
                cases.Add(Redis8ParityKit.Scripts(Suite, "T-JSN-" + (115 + part).ToString(CultureInfo.InvariantCulture), "Captured JSON blocks " + first + " to " + last + " live over RESP (" + scripts.Count + " scripts)", scripts));
            }

            // T-JSN-118: keyspace commands on a JSON key, and SCAN TYPE ReJSON-RL.
            RedisScript keyspace = Redis8ParityKit.Keyspace("T-JSN-118 keyspace",
                new string[] { "JSON.SET {k} $ '{\"a\":[1,2],\"b\":{\"c\":\"x\"}}'" },
                new string[] { "JSON.GET {k}", "JSON.TYPE {k} $.b", "JSON.OBJLEN {k}", "JSON.ARRLEN {k} $.a" },
                new string[] { "JSON.NUMINCRBY {k} $.a[0] 2", "JSON.SET {k} $.z 1" });
            cases.Add(Redis8ParityKit.KeyspaceCase(Suite, "T-JSN-118", "TYPE, OBJECT, MEMORY USAGE, COPY, RENAME, DEL, expiry, WRONGTYPE, and SCAN TYPE ReJSON-RL", keyspace, "ReJSON-RL"));

            // T-JSN-119: the command table and arity errors.
            cases.Add(Redis8ParityKit.Scripts(Suite, "T-JSN-119", "COMMAND INFO and DOCS, COMMAND LIST, and arity errors for every JSON command",
                new RedisScript[] { Redis8ParityKit.CommandTable("T-JSN-119", "ReJSON", DataTypeFamilyEnum.Json) }));

            // T-JSN-120: formatting, numbers, legacy and JSONPath replies, and errors, in both protocols.
            cases.Add(Redis8ParityKit.Script(Suite, "T-JSN-120", "Formatting, number output, RESP2 and RESP3 shapes, and error texts", @"
JSON.SET {p}j $ '{""a"":1,""b"":[1,2.5,""x"",null,true,{""c"":[]}],""d"":{""e"":-0.0,""f"":1e300,""g"":12345678901234567890}}'
JSON.GET {p}j
JSON.GET {p}j INDENT ""  "" NEWLINE ""\n"" SPACE "" "" $
JSON.GET {p}j INDENT ""\t"" .b
JSON.GET {p}j NEWLINE ""\r\n"" .d
JSON.GET {p}j $..c
JSON.GET {p}j $.b[*]
JSON.GET {p}j $.b[-1:]
JSON.GET {p}j $.b[::-1]
JSON.GET {p}j '$.b[?(@ > 1)]'
JSON.GET {p}j .nosuch
JSON.GET {p}j $.nosuch
JSON.RESP {p}j
JSON.RESP {p}j $.b
JSON.RESP {p}j .d
JSON.TYPE {p}j $..*
JSON.NUMINCRBY {p}j $.a 1.5
JSON.NUMINCRBY {p}j .a 1e308
JSON.NUMINCRBY {p}j .a 1e308
JSON.NUMMULTBY {p}j $.d.f 10
JSON.NUMINCRBY {p}j $.b[*] 1
JSON.STRAPPEND {p}j $.b[2] '""yz""'
JSON.STRAPPEND {p}j .b[2] '""!""'
JSON.STRLEN {p}j $..*
JSON.ARRAPPEND {p}j $.d 1
JSON.ARRINDEX {p}j $.b '""xyz!""'
JSON.ARRINDEX {p}j $.b null 0 -1
JSON.ARRPOP {p}j $.b -1
JSON.ARRPOP {p}j .b 100
JSON.ARRTRIM {p}j $.b 1 -2
JSON.ARRTRIM {p}j $.b 5 1
JSON.GET {p}j $.b
JSON.OBJKEYS {p}j $..*
JSON.OBJLEN {p}j .d
JSON.TOGGLE {p}j $.a
JSON.CLEAR {p}j $.d
JSON.GET {p}j
JSON.SET {p}j $.x.y 1
JSON.SET {p}j $ 1 NX
JSON.SET {p}j $ 1 XX
JSON.SET {p}j $ '[1,'
JSON.SET {p}j $ 1 BOGUS
JSON.SET {p}new .a 1
JSON.GET {p}j BOGUS
JSON.GET {p}j $[
JSON.MSET {p}a $ 1 {p}b $ '""s""' {p}c $
JSON.MSET {p}a $ 1 {p}b $ '""s""'
JSON.MGET {p}a {p}b {p}missing $
JSON.MGET {p}a {p}b .
JSON.MERGE {p}a $ '{""k"":1}'
JSON.MERGE {p}c $ '{""k"":{""l"":null,""m"":2}}'
JSON.GET {p}c
JSON.MERGE {p}c $.k '{""m"":null}'
JSON.GET {p}c
JSON.DEL {p}c $.k
JSON.DEL {p}c
EXISTS {p}c
JSON.FORGET {p}a
JSON.DEBUG HELP
JSON.DEBUG FOO
JSON.ARRPOP {p}missing
JSON.STRLEN {p}missing
JSON.OBJKEYS {p}missing
JSON.TYPE {p}missing
JSON.RESP {p}missing
SET {p}str v
JSON.GET {p}str
JSON.MGET {p}str $
JSON.SET {p}str $ 1
JSON.DEL {p}str
"));
            return new TestSuiteDescriptor(Suite, "T-RPS JSON over RESP (T-JSN-115 to 120)", cases);
        }
    }
}
