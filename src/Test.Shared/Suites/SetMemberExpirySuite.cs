namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-SME: set-member expiry (D36, M10A) per target (D26). T-SME-01 to T-SME-28 run RESP3 scripts through the
    /// shared server's RESP listener and, at the same time, through the reference Redis 8.12.1, so every expected
    /// reply is Redis's; T-SME-29 and T-SME-30 check the engine underneath (Memory accounting and active expiry;
    /// Durable member counters and the expiry sweeper).
    /// </summary>
    public static class SetMemberExpirySuite
    {
        private const string BaseId = "SetMemberExpiry";
        private const string Wrong = "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
        private const string Far = "4102444800000";
        private const string Farther = "4102444900000";

        /// <summary>
        /// Build the suite for a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            string suite = TestTarget.SuiteId(BaseId, target);
            string? skip = target == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable() ? "PostgreSQL test database unavailable" : null;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            void Resp(string id, string name, Action<RespDiffScript> build)
            {
                cases.Add(new TestCaseDescriptor(suite, id, id + ": " + name, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(target, ct).ConfigureAwait(false);
                    RespDiffScript script = new RespDiffScript();
                    build(script);
                    await script.RunAsync(server.RespPort, ct).ConfigureAwait(false);
                }, skipReason: skip));
            }

            Resp("T-SME-01", "SADDEX creates a set whose members carry the expiry; TYPE is set and the encoding listpackex", s => s
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", Far, "MEMBERS", "2", "a", "b")
                .Reply("*2\r\n:" + Far + "\r\n:" + Far + "\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "2", "a", "b")
                .Reply("+set\r\n", "TYPE", "{p}k")
                .Reply(":2\r\n", "SCARD", "{p}k")
                .Reply("$10\r\nlistpackex\r\n", "OBJECT", "ENCODING", "{p}k")
                .Reply(":0\r\n", "SADDEX", "{p}k", "PXAT", Far, "MEMBERS", "2", "a", "a"));

            Resp("T-SME-02", "SADDEX MNX and MXX are all-or-nothing; MXX never creates the key", s => s
                .Reply(":2\r\n", "SADD", "{p}k", "a", "b")
                .Reply(":0\r\n", "SADDEX", "{p}k", "MNX", "PXAT", Far, "MEMBERS", "2", "b", "c")
                .Reply(":0\r\n", "SISMEMBER", "{p}k", "c")
                .Reply(":0\r\n", "SADDEX", "{p}k", "MXX", "PXAT", Far, "MEMBERS", "2", "a", "c")
                .Reply(":1\r\n", "SADDEX", "{p}k", "MXX", "PXAT", Far, "MEMBERS", "2", "a", "b")
                .Reply(":1\r\n", "SADDEX", "{p}k", "MNX", "MEMBERS", "1", "c")
                .Reply("*3\r\n:" + Far + "\r\n:" + Far + "\r\n:-1\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "3", "a", "b", "c")
                .Reply(":0\r\n", "SADDEX", "{p}none", "MXX", "MEMBERS", "1", "a")
                .Reply(":0\r\n", "EXISTS", "{p}none")
                .Reply(":1\r\n", "SADDEX", "{p}new", "MNX", "MEMBERS", "1", "a")
                .Reply(":1\r\n", "EXISTS", "{p}new"));

            Resp("T-SME-03", "SADDEX without a time clears member expiries, KEEPTTL keeps them, and only changes count", s => s
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", Far, "MEMBERS", "2", "a", "b")
                .Reply(":1\r\n", "SADDEX", "{p}k", "KEEPTTL", "MEMBERS", "2", "a", "c")
                .Reply(":0\r\n", "SADDEX", "{p}k", "KEEPTTL", "MEMBERS", "2", "a", "c")
                .Reply("*3\r\n:" + Far + "\r\n:" + Far + "\r\n:-1\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "3", "a", "b", "c")
                .Reply(":1\r\n", "SADDEX", "{p}k", "MEMBERS", "1", "a")
                .Reply(":0\r\n", "SADDEX", "{p}k", "MEMBERS", "2", "a", "c")
                .Reply("*3\r\n:-1\r\n:" + Far + "\r\n:-1\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "3", "a", "b", "c")
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", Farther, "MEMBERS", "1", "b")
                .Reply("*1\r\n:" + Farther + "\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "1", "b"));

            Resp("T-SME-04", "SADDEX with a past time deletes the members that exist, adds none, and never creates the key", s => s
                .Reply(":3\r\n", "SADD", "{p}k", "a", "b", "c")
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", "1", "MEMBERS", "3", "a", "b", "z")
                .Reply(":0\r\n", "SISMEMBER", "{p}k", "z")
                .Reply(":1\r\n", "SCARD", "{p}k")
                .Reply(":0\r\n", "SADDEX", "{p}k", "EXAT", "1", "MEMBERS", "1", "z")
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", "1", "MEMBERS", "1", "c")
                .Reply(":0\r\n", "EXISTS", "{p}k")
                .Reply(":0\r\n", "SADDEX", "{p}n", "PXAT", "1", "MEMBERS", "1", "a")
                .Reply(":0\r\n", "EXISTS", "{p}n"));

            Resp("T-SME-05", "SEXPIRE and its variants honor NX, XX, GT, and LT per member", s => s
                .Reply(":3\r\n", "SADD", "{p}k", "a", "b", "c")
                .Reply("*2\r\n:1\r\n:-2\r\n", "SPEXPIREAT", "{p}k", Far, "NX", "MEMBERS", "2", "a", "x")
                .Reply("*2\r\n:0\r\n:1\r\n", "SPEXPIREAT", "{p}k", Far, "NX", "MEMBERS", "2", "a", "b")
                .Reply("*2\r\n:1\r\n:0\r\n", "SPEXPIREAT", "{p}k", Farther, "XX", "MEMBERS", "2", "a", "c")
                .Reply("*3\r\n:0\r\n:1\r\n:0\r\n", "SPEXPIREAT", "{p}k", Farther, "GT", "MEMBERS", "3", "a", "b", "c")
                .Reply("*3\r\n:1\r\n:1\r\n:1\r\n", "SPEXPIREAT", "{p}k", Far, "LT", "MEMBERS", "3", "a", "b", "c")
                .Reply("*3\r\n:" + Far + "\r\n:" + Far + "\r\n:" + Far + "\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "3", "a", "b", "c")
                .Reply("*1\r\n:1\r\n", "SEXPIREAT", "{p}k", "4102444800", "MEMBERS", "1", "b")
                .Reply("*1\r\n:1\r\n", "SEXPIRE", "{p}k", "1000", "MEMBERS", "1", "a")
                .Reply("*1\r\n:1\r\n", "SPEXPIRE", "{p}k", "1000000", "MEMBERS", "1", "a"));

            Resp("T-SME-06", "A zero or past time deletes the member (2), a repeat is then missing (-2), and the last one deletes the key", s => s
                .Reply(":2\r\n", "SADD", "{p}k", "a", "b")
                .Reply("*2\r\n:2\r\n:-2\r\n", "SEXPIRE", "{p}k", "0", "MEMBERS", "2", "a", "a")
                .Reply("*1\r\n:2\r\n", "SPEXPIREAT", "{p}k", "1", "MEMBERS", "1", "b")
                .Reply(":0\r\n", "EXISTS", "{p}k")
                .Reply("*1\r\n:-2\r\n", "SEXPIRE", "{p}k", "10", "MEMBERS", "1", "a"));

            Resp("T-SME-07", "SPERSIST removes member expiries and reports -1 and -2", s => s
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", Far, "MEMBERS", "2", "a", "b")
                .Reply(":1\r\n", "SADD", "{p}k", "c")
                .Reply("*4\r\n:1\r\n:-1\r\n:-2\r\n:-1\r\n", "SPERSIST", "{p}k", "MEMBERS", "4", "a", "c", "x", "a")
                .Reply("*2\r\n:-1\r\n:" + Far + "\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "2", "a", "b")
                .Reply("*1\r\n:-2\r\n", "SPERSIST", "{p}none", "MEMBERS", "1", "a"));

            Resp("T-SME-08", "STTL rounds up to seconds and SPTTL counts milliseconds", s => s
                .Reply(":1\r\n", "SADDEX", "{p}k", "PX", "100000", "MEMBERS", "1", "a")
                .Reply(":1\r\n", "SADD", "{p}k", "b")
                .Reply("*3\r\n:100\r\n:-1\r\n:-2\r\n", "STTL", "{p}k", "MEMBERS", "3", "a", "b", "x")
                .Pattern("\\*1\\r\\n:(99\\d\\d\\d|100000)\\r\\n", "SPTTL", "{p}k", "MEMBERS", "1", "a")
                .Reply("*1\r\n:-2\r\n", "STTL", "{p}none", "MEMBERS", "1", "a"));

            Resp("T-SME-09", "SEXPIRETIME rounds the millisecond expiry up to whole seconds", s => s
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", "4102444800001", "MEMBERS", "1", "a")
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", "4102444800000", "MEMBERS", "1", "b")
                .Reply("*2\r\n:4102444801\r\n:4102444800\r\n", "SEXPIRETIME", "{p}k", "MEMBERS", "2", "a", "b")
                .Reply("*2\r\n:4102444800001\r\n:4102444800000\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "2", "a", "b"));

            Resp("T-SME-10", "An expired member is gone for SISMEMBER, SMISMEMBER, SCARD, and STTL", s => s
                .Reply(":3\r\n", "SADD", "{p}k", "a", "b", "c")
                .Reply("*2\r\n:1\r\n:1\r\n", "SPEXPIRE", "{p}k", "200", "MEMBERS", "2", "a", "b")
                .Sleep(700)
                .Reply(":0\r\n", "SISMEMBER", "{p}k", "a")
                .Reply("*3\r\n:0\r\n:0\r\n:1\r\n", "SMISMEMBER", "{p}k", "a", "b", "c")
                .Reply(":1\r\n", "SCARD", "{p}k")
                .Reply("*2\r\n:-2\r\n:-1\r\n", "STTL", "{p}k", "MEMBERS", "2", "a", "c"));

            Resp("T-SME-11", "When the last member expires the key is deleted", s => s
                .Reply(":1\r\n", "SADDEX", "{p}k", "PX", "200", "MEMBERS", "2", "a", "b")
                .Sleep(1000)
                .Reply(":0\r\n", "EXISTS", "{p}k")
                .Reply("+none\r\n", "TYPE", "{p}k")
                .Reply("~0\r\n", "SMEMBERS", "{p}k"));

            Resp("T-SME-12", "SMOVE carries the member's expiry to a new or existing destination", s => s
                .Reply(":3\r\n", "SADD", "{p}a", "a", "b", "c")
                .Reply("*1\r\n:1\r\n", "SPEXPIREAT", "{p}a", Far, "MEMBERS", "1", "a")
                .Reply(":2\r\n", "SADD", "{p}b", "a", "x")
                .Reply(":1\r\n", "SMOVE", "{p}a", "{p}b", "a")
                .Reply("*2\r\n:" + Far + "\r\n:-1\r\n", "SPEXPIRETIME", "{p}b", "MEMBERS", "2", "a", "x")
                .Reply("*1\r\n:1\r\n", "SPEXPIREAT", "{p}a", Farther, "MEMBERS", "1", "b")
                .Reply(":1\r\n", "SMOVE", "{p}a", "{p}n", "b")
                .Reply("*1\r\n:" + Farther + "\r\n", "SPEXPIRETIME", "{p}n", "MEMBERS", "1", "b")
                .Reply("$10\r\nlistpackex\r\n", "OBJECT", "ENCODING", "{p}n"));

            Resp("T-SME-13", "SMOVE of a member without an expiry clears the destination member's; SMOVE to the same key reports membership", s => s
                .Reply(":2\r\n", "SADD", "{p}a", "c", "z")
                .Reply(":1\r\n", "SADDEX", "{p}b", "PXAT", Farther, "MEMBERS", "1", "c")
                .Reply(":1\r\n", "SMOVE", "{p}a", "{p}b", "c")
                .Reply("*1\r\n:-1\r\n", "SPEXPIRETIME", "{p}b", "MEMBERS", "1", "c")
                .Reply(":1\r\n", "SMOVE", "{p}b", "{p}b", "c")
                .Reply(":0\r\n", "SMOVE", "{p}b", "{p}b", "nope")
                .Reply(":0\r\n", "SMOVE", "{p}a", "{p}b", "nope"));

            Resp("T-SME-14", "SINTERSTORE gives each member the nearest expiry among the sources that have one", s => s
                .Reply(":3\r\n", "SADD", "{p}a", "a", "b", "c")
                .Reply(":3\r\n", "SADD", "{p}b", "a", "b", "d")
                .Reply("*2\r\n:1\r\n:1\r\n", "SPEXPIREAT", "{p}a", Far, "MEMBERS", "2", "a", "b")
                .Reply("*1\r\n:1\r\n", "SPEXPIREAT", "{p}b", Farther, "MEMBERS", "1", "a")
                .Reply(":2\r\n", "SINTERSTORE", "{p}d", "{p}a", "{p}b")
                .Reply("*2\r\n:" + Far + "\r\n:" + Far + "\r\n", "SPEXPIRETIME", "{p}d", "MEMBERS", "2", "a", "b"));

            Resp("T-SME-15", "SUNIONSTORE gives each member the farthest expiry among the sources that have one", s => s
                .Reply(":3\r\n", "SADD", "{p}a", "a", "b", "c")
                .Reply(":3\r\n", "SADD", "{p}b", "a", "b", "d")
                .Reply("*2\r\n:1\r\n:1\r\n", "SPEXPIREAT", "{p}a", Far, "MEMBERS", "2", "a", "b")
                .Reply("*1\r\n:1\r\n", "SPEXPIREAT", "{p}b", Farther, "MEMBERS", "1", "a")
                .Reply(":4\r\n", "SUNIONSTORE", "{p}d", "{p}a", "{p}b")
                .Reply("*4\r\n:" + Farther + "\r\n:" + Far + "\r\n:-1\r\n:-1\r\n", "SPEXPIRETIME", "{p}d", "MEMBERS", "4", "a", "b", "c", "d"));

            Resp("T-SME-16", "SDIFFSTORE keeps the first set's member expiries", s => s
                .Reply(":3\r\n", "SADD", "{p}a", "a", "b", "c")
                .Reply("*1\r\n:1\r\n", "SPEXPIREAT", "{p}a", Far, "MEMBERS", "1", "c")
                .Reply(":1\r\n", "SADD", "{p}b", "a")
                .Reply(":2\r\n", "SDIFFSTORE", "{p}d", "{p}a", "{p}b")
                .Reply("*2\r\n:-1\r\n:" + Far + "\r\n", "SPEXPIRETIME", "{p}d", "MEMBERS", "2", "b", "c"));

            Resp("T-SME-17", "COPY copies member expiries", s => s
                .Reply(":3\r\n", "SADD", "{p}a", "a", "b", "c")
                .Reply("*2\r\n:1\r\n:1\r\n", "SPEXPIREAT", "{p}a", Far, "MEMBERS", "2", "a", "b")
                .Reply(":1\r\n", "COPY", "{p}a", "{p}c")
                .Reply("*3\r\n:" + Far + "\r\n:" + Far + "\r\n:-1\r\n", "SPEXPIRETIME", "{p}c", "MEMBERS", "3", "a", "b", "c")
                .Reply("$10\r\nlistpackex\r\n", "OBJECT", "ENCODING", "{p}c")
                .Reply(":3\r\n", "SCARD", "{p}c"));

            Resp("T-SME-18", "RENAME keeps member expiries", s => s
                .Reply(":1\r\n", "SADDEX", "{p}a", "PXAT", Far, "MEMBERS", "1", "a")
                .Reply(":1\r\n", "SADD", "{p}a", "c")
                .Reply("+OK\r\n", "RENAME", "{p}a", "{p}r")
                .Reply("*2\r\n:" + Far + "\r\n:-1\r\n", "SPEXPIRETIME", "{p}r", "MEMBERS", "2", "a", "c")
                .Reply(":0\r\n", "EXISTS", "{p}a"));

            Resp("T-SME-19", "SPOP and SRANDMEMBER never return an expired member", s => s
                .Reply(":1\r\n", "SADDEX", "{p}a", "PX", "200", "MEMBERS", "3", "a", "b", "c")
                .Reply(":1\r\n", "SADD", "{p}a", "z")
                .Reply(":1\r\n", "SADDEX", "{p}b", "PX", "200", "MEMBERS", "1", "a")
                .Reply(":1\r\n", "SADD", "{p}b", "y")
                .Sleep(700)
                .Reply("*1\r\n$1\r\nz\r\n", "SRANDMEMBER", "{p}a", "5")
                .Reply("$1\r\nz\r\n", "SRANDMEMBER", "{p}a")
                .Reply("$1\r\ny\r\n", "SPOP", "{p}b")
                .Reply(":0\r\n", "EXISTS", "{p}b"));

            Resp("T-SME-20", "SINTER, SUNION, and SDIFF skip expired members", s => s
                .Reply(":3\r\n", "SADD", "{p}a", "a", "b", "c")
                .Reply(":2\r\n", "SADD", "{p}b", "b", "c")
                .Reply("*2\r\n:1\r\n:1\r\n", "SPEXPIRE", "{p}a", "200", "MEMBERS", "2", "a", "b")
                .Reply("*1\r\n:1\r\n", "SPEXPIRE", "{p}b", "200", "MEMBERS", "1", "c")
                .Sleep(700)
                .Reply("~0\r\n", "SINTER", "{p}a", "{p}b")
                .Reply("~1\r\n$1\r\nc\r\n", "SDIFF", "{p}a", "{p}b")
                .Reply("~1\r\n$1\r\nb\r\n", "SDIFF", "{p}b", "{p}a")
                .Reply(":2\r\n", "SUNIONSTORE", "{p}u", "{p}a", "{p}b")
                .Reply("*2\r\n$1\r\nb\r\n$1\r\nc\r\n", "SORT", "{p}u", "ALPHA"));

            Resp("T-SME-21", "SINTERCARD and SSCAN skip expired members", s => s
                .Reply(":3\r\n", "SADD", "{p}a", "a", "b", "c")
                .Reply(":3\r\n", "SADD", "{p}b", "a", "b", "c")
                .Reply("*2\r\n:1\r\n:1\r\n", "SPEXPIRE", "{p}a", "200", "MEMBERS", "2", "a", "b")
                .Sleep(700)
                .Reply(":1\r\n", "SINTERCARD", "2", "{p}a", "{p}b")
                .Reply("*2\r\n$1\r\n0\r\n*1\r\n$1\r\nc\r\n", "SSCAN", "{p}a", "0"));

            Resp("T-SME-22", "SADD keeps an existing member's expiry; a member added after its expiry has none", s => s
                .Reply(":1\r\n", "SADDEX", "{p}k", "PXAT", Far, "MEMBERS", "1", "a")
                .Reply(":0\r\n", "SADD", "{p}k", "a")
                .Reply("*1\r\n:" + Far + "\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "1", "a")
                .Reply(":1\r\n", "SADDEX", "{p}k", "PX", "200", "MEMBERS", "1", "b")
                .Sleep(700)
                .Reply(":1\r\n", "SADD", "{p}k", "b")
                .Reply("*1\r\n:-1\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "1", "b"));

            Resp("T-SME-23", "An intset becomes listpackex when a member gets an expiry; SREM drops the member and its expiry", s => s
                .Reply(":2\r\n", "SADD", "{p}k", "1", "2")
                .Reply("$6\r\nintset\r\n", "OBJECT", "ENCODING", "{p}k")
                .Reply("*1\r\n:1\r\n", "SEXPIREAT", "{p}k", "4102444800", "MEMBERS", "1", "1")
                .Reply("$10\r\nlistpackex\r\n", "OBJECT", "ENCODING", "{p}k")
                .Reply(":1\r\n", "SREM", "{p}k", "1")
                .Reply(":1\r\n", "SADD", "{p}k", "1")
                .Reply("*1\r\n:-1\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "1", "1"));

            Resp("T-SME-24", "A large set with member expiries is a hashtable", s =>
            {
                List<string> args = new List<string> { "SADDEX", "{p}k", "PXAT", Far, "MEMBERS", "200" };
                for (int i = 0; i < 200; i++) args.Add("m" + i.ToString(CultureInfo.InvariantCulture));
                s.Reply(":1\r\n", args.ToArray())
                    .Reply(":200\r\n", "SCARD", "{p}k")
                    .Reply("$9\r\nhashtable\r\n", "OBJECT", "ENCODING", "{p}k")
                    .Reply("*1\r\n:" + Far + "\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "1", "m199");
            });

            Resp("T-SME-25", "Arity and argument errors match Redis's texts for every command", s => s
                .Reply(":1\r\n", "SADD", "{p}k", "x")
                .Reply("-ERR wrong number of arguments for 'saddex' command\r\n", "SADDEX", "{p}k")
                .Reply("-ERR wrong number of arguments for 'sttl' command\r\n", "STTL", "{p}k", "MEMBERS")
                .Reply("-ERR wrong number of arguments for 'spersist' command\r\n", "SPERSIST", "{p}k", "MEMBERS", "1")
                .Reply("-ERR wrong number of arguments for 'sexpire' command\r\n", "SEXPIRE", "{p}k", "1", "MEMBERS")
                .Reply("-ERR wrong number of arguments for 'spexpireat' command\r\n", "SPEXPIREAT", "{p}k", "1", "MEMBERS")
                .Reply("-ERR missing MEMBERS argument\r\n", "SADDEX", "{p}k", "EX", "10", "MNX")
                .Reply("-ERR invalid expire time in 'spexpire' command\r\n", "SPEXPIRE", "{p}k", "70368744177664", "MEMBERS", "1", "x")
                .Reply("-ERR invalid expire time in 'sexpireat' command\r\n", "SEXPIREAT", "{p}k", "70368744178", "MEMBERS", "1", "x")
                .Reply("-ERR invalid expire time in 'saddex' command\r\n", "SADDEX", "{p}k", "PXAT", "70368744177664", "MEMBERS", "1", "x")
                .Reply("-ERR Mandatory argument MEMBERS is missing or not at the right position\r\n", "SPTTL", "{p}k", "1", "MEMBERS", "x")
                .Reply("-ERR The `nummembers` parameter must match the number of arguments\r\n", "SEXPIRETIME", "{p}k", "MEMBERS", "2", "x")
                .Reply("-ERR Number of members must be a positive integer\r\n", "SPEXPIRETIME", "{p}k", "MEMBERS", "0", "x")
                .Reply("-ERR Multiple condition flags specified\r\n", "SPEXPIRE", "{p}k", "10", "GT", "LT", "MEMBERS", "1", "x")
                .Reply("-ERR unknown argument: BAD\r\n", "SPEXPIRE", "{p}k", "10", "MEMBERS", "1", "x", "BAD")
                .Reply("-ERR Only one of MXX or MNX arguments can be specified\r\n", "SADDEX", "{p}k", "MNX", "MNX", "MEMBERS", "1", "x"));

            Resp("T-SME-26", "Every member-expiry command answers WRONGTYPE on a key of another type", s => s
                .Reply("+OK\r\n", "SET", "{p}s", "v")
                .Reply(Wrong, "SADDEX", "{p}s", "MEMBERS", "1", "a")
                .Reply(Wrong, "SEXPIRE", "{p}s", "10", "MEMBERS", "1", "a")
                .Reply(Wrong, "SPEXPIRE", "{p}s", "10", "MEMBERS", "1", "a")
                .Reply(Wrong, "SEXPIREAT", "{p}s", "10", "MEMBERS", "1", "a")
                .Reply(Wrong, "SPEXPIREAT", "{p}s", "10", "MEMBERS", "1", "a")
                .Reply(Wrong, "STTL", "{p}s", "MEMBERS", "1", "a")
                .Reply(Wrong, "SPTTL", "{p}s", "MEMBERS", "1", "a")
                .Reply(Wrong, "SEXPIRETIME", "{p}s", "MEMBERS", "1", "a")
                .Reply(Wrong, "SPEXPIRETIME", "{p}s", "MEMBERS", "1", "a")
                .Reply(Wrong, "SPERSIST", "{p}s", "MEMBERS", "1", "a"));

            Resp("T-SME-27", "SORT and SORT ... STORE skip expired members", s => s
                .Reply(":3\r\n", "SADD", "{p}k", "3", "1", "2")
                .Reply("*1\r\n:1\r\n", "SPEXPIRE", "{p}k", "200", "MEMBERS", "1", "2")
                .Sleep(700)
                .Reply("*2\r\n$1\r\n1\r\n$1\r\n3\r\n", "SORT", "{p}k")
                .Reply(":2\r\n", "SORT", "{p}k", "STORE", "{p}d")
                .Reply("*2\r\n$1\r\n1\r\n$1\r\n3\r\n", "LRANGE", "{p}d", "0", "-1"));

            Resp("T-SME-28", "SMOVE of an expired member moves nothing and creates no destination", s => s
                .Reply(":1\r\n", "SADDEX", "{p}a", "PX", "200", "MEMBERS", "1", "x")
                .Reply(":1\r\n", "SADD", "{p}a", "y")
                .Sleep(700)
                .Reply(":0\r\n", "SMOVE", "{p}a", "{p}b", "x")
                .Reply(":0\r\n", "EXISTS", "{p}b")
                .Reply(":1\r\n", "SMOVE", "{p}a", "{p}b", "y")
                .Reply(":0\r\n", "EXISTS", "{p}a")
                .Reply("*1\r\n:-1\r\n", "SPEXPIRETIME", "{p}b", "MEMBERS", "1", "y"));

            if (target == TestTargetEnum.Memory)
            {
                cases.Add(new TestCaseDescriptor(suite, "T-SME-29", "T-SME-29: Member expiries are charged 32 bytes each and every byte is released when members expire", async ct =>
                {
                    ManualMemoryClock clock = new ManualMemoryClock();
                    using (MemoryStore store = TestTarget.NewStore(clock: clock))
                    using (EngineHarness h = new EngineHarness(store))
                    {
                        long empty = store.Accountant.UsedBytes;
                        await h.RunAsync("SADD", "s", "keep").ConfigureAwait(false);
                        long baseline = store.Accountant.UsedBytes;
                        long due = clock.UnixTimeMilliseconds + 1000;
                        await h.RunAsync("SADDEX", "s", "PXAT", due.ToString(CultureInfo.InvariantCulture), "MEMBERS", "2", "ab", "cd").ConfigureAwait(false);
                        Check.Equal(baseline + 2 * (2 + MemoryAccountant.SetMemberBytes(0) + MemoryAccountant.SetMemberExpiryBytes), store.Accountant.UsedBytes, "two members with expiries");
                        Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "charged bytes match a recount");
                        await h.RunAsync("SPERSIST", "s", "MEMBERS", "1", "ab").ConfigureAwait(false);
                        Check.Equal(baseline + 2 * (2 + MemoryAccountant.SetMemberBytes(0)) + MemoryAccountant.SetMemberExpiryBytes, store.Accountant.UsedBytes, "SPERSIST releases 32 bytes");
                        await h.RunAsync("SREM", "s", "ab").ConfigureAwait(false);

                        clock.Advance(TimeSpan.FromSeconds(2));
                        Check.Equal("*1\r\n$4\r\nkeep\r\n", CommandReplyWire.Render(await h.RunAsync("SORT", "s", "ALPHA").ConfigureAwait(false), ReplyProtocolEnum.Resp3), "only keep is left");
                        Check.Equal(baseline, store.Accountant.UsedBytes, "back to the baseline");
                        Check.Equal(0, store.ExpiryIndex.HashFields.Count, "nothing left to track");
                        await h.RunAsync("DEL", "s").ConfigureAwait(false);
                        Check.Equal(empty, store.Accountant.UsedBytes, "empty again");
                    }
                }));

                cases.Add(new TestCaseDescriptor(suite, "T-SME-30", "T-SME-30: Active expiry removes due members, raises SetMembersExpired, and removes a set with its last member", async ct =>
                {
                    ManualMemoryClock clock = new ManualMemoryClock();
                    using (MemoryStore store = TestTarget.NewStore(clock: clock))
                    using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                    using (EngineHarness h = new EngineHarness(store))
                    {
                        ConcurrentQueue<MemoryFieldsExpiredEventArgs> events = new ConcurrentQueue<MemoryFieldsExpiredEventArgs>();
                        store.SetMembersExpired += (sender, args) => events.Enqueue(args);
                        string due = (clock.UnixTimeMilliseconds + 1000).ToString(CultureInfo.InvariantCulture);
                        await h.RunAsync("SADDEX", "a", "PXAT", due, "MEMBERS", "2", "x", "y").ConfigureAwait(false);
                        await h.RunAsync("SADD", "a", "z").ConfigureAwait(false);
                        await h.RunAsync("SADDEX", "b", "PXAT", due, "MEMBERS", "1", "x").ConfigureAwait(false);
                        Check.Equal(2, store.ExpiryIndex.HashFields.Count, "two sets tracked");

                        clock.Advance(TimeSpan.FromSeconds(2));
                        MemoryActiveExpiryResult result = active.RunPass();
                        Check.Equal(3L, result.MembersExpired, "x, y, and b's x");
                        Check.Equal(1L, result.KeysRemovedByFields, "b removed with its last member");
                        Check.Equal(2, events.Count, "one event per set");
                        Check.True(h.Entry("b") == null, "b is gone");
                        MemoryEntry? a = h.Entry("a");
                        Check.True(a != null && a.Value.MemberCount == 1, "a keeps z");
                        Check.Equal(0, store.ExpiryIndex.HashFields.Count, "nothing left to track");
                        Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "bytes settled");
                    }
                }));
            }
            else if (skip != null)
            {
                cases.Add(new TestCaseDescriptor(suite, "T-SME-29", "T-SME-29: Lazy member expiry keeps member_count and member_bytes exact", _ => Task.CompletedTask, skipReason: skip));
                cases.Add(new TestCaseDescriptor(suite, "T-SME-30", "T-SME-30: The sweeper removes expired members and the set with its last member", _ => Task.CompletedTask, skipReason: skip));
            }
            else
            {
                cases.Add(DbTest.StackCase(suite, "T-SME-29", "T-SME-29: Lazy member expiry keeps member_count and member_bytes exact", async (stack, ct) =>
                {
                    DataTypeContext context = await ContextAsync(stack, ct).ConfigureAwait(false);
                    using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                    {
                        await ExpectAsync(engine, context, ":1\r\n", ct, "SADDEX", "s", "PX", "300", "MEMBERS", "2", "aa", "bbb").ConfigureAwait(false);
                        await ExpectAsync(engine, context, ":1\r\n", ct, "SADD", "s", "c").ConfigureAwait(false);
                        Extent before = (await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "s", ct).ConfigureAwait(false))!;
                        Check.Equal(3L, before.MemberCount, "three members");
                        Check.Equal(6L, before.MemberBytes, "member bytes");
                        // Member expiry is judged on the PostgreSQL clock: wait for the state rather than sleep a fixed time.
                        Check.True(await TestWait.UntilAsync(async () => await EngineScript.ExecuteAsync(engine, context, new string[] { "SCARD", "s" }, ct).ConfigureAwait(false) == ":1\r\n", ct).ConfigureAwait(false), "SCARD s after the members expire");
                        Extent after = (await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "s", ct).ConfigureAwait(false))!;
                        Check.Equal(1L, after.MemberCount, "member_count follows the purge");
                        Check.Equal(1L, after.MemberBytes, "member_bytes follows the purge");
                        Check.Equal(1L, await CountMemberRowsAsync(stack, after.Id, ct).ConfigureAwait(false), "one member row left");
                        await ExpectAsync(engine, context, "*1\r\n:2\r\n", ct, "SEXPIRE", "s", "0", "MEMBERS", "1", "c").ConfigureAwait(false);
                        Check.True(await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "s", ct).ConfigureAwait(false) == null, "the set is deleted with its last member");
                    }
                }));

                cases.Add(DbTest.StackCase(suite, "T-SME-30", "T-SME-30: The sweeper removes expired members, publishes sexpired, and deletes the set with its last member", async (stack, ct) =>
                {
                    DataTypeContext context = await ContextAsync(stack, ct).ConfigureAwait(false);
                    using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                    using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                    {
                        await ExpectAsync(engine, context, ":1\r\n", ct, "SADDEX", "a", "PX", "300", "MEMBERS", "2", "x", "y").ConfigureAwait(false);
                        await ExpectAsync(engine, context, ":1\r\n", ct, "SADD", "a", "z").ConfigureAwait(false);
                        await ExpectAsync(engine, context, ":1\r\n", ct, "SADDEX", "b", "PX", "300", "MEMBERS", "1", "x").ConfigureAwait(false);
                        Extent b = (await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "b", ct).ConfigureAwait(false))!;
                        // Member expiry is judged on the PostgreSQL clock: sweep until the three members are due and gone.
                        long removed = 0;
                        await TestWait.UntilAsync(async () =>
                        {
                            removed += await stack.Sweeper.SweepSetMembersAsync(ct).ConfigureAwait(false);
                            return removed >= 3;
                        }, ct).ConfigureAwait(false);
                        Check.True(removed >= 3, "at least the three expired members were removed");
                        Extent? a = await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "a", ct).ConfigureAwait(false);
                        Check.True(a != null && a.MemberCount == 1 && a.MemberBytes == 1, "a keeps z with exact counters");
                        Check.True(await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "b", ct).ConfigureAwait(false) == null, "b is deleted");
                        Check.Equal(0L, await CountMemberRowsAsync(stack, b.Id, ct).ConfigureAwait(false), "b's member rows are gone");

                        bool sawExpired = false;
                        bool sawDeleted = false;
                        for (int i = 0; i < 50 && !(sawExpired && sawDeleted); i++)
                        {
                            ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub).ConfigureAwait(false);
                            if (evt == null) break;
                            if (evt.EventType == ObjectEventTypeEnum.Modified && evt.Command == "sexpired" && evt.ValueType == ValueTypeEnum.Set) sawExpired = true;
                            if (evt.EventType == ObjectEventTypeEnum.Deleted && evt.Key == "b" && evt.Command == "del") sawDeleted = true;
                        }
                        Check.True(sawExpired, "Modified sexpired published");
                        Check.True(sawDeleted, "Deleted named del published for b");
                    }
                }));
            }

            return new TestSuiteDescriptor(suite, TestTarget.DisplayName("Set member expiry (T-SME)", target), cases);
        }

        #region Private-Methods

        private static async Task<DataTypeContext> ContextAsync(ServiceStack stack, CancellationToken token)
        {
            ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, token).ConfigureAwait(false);
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            return context;
        }

        private static async Task ExpectAsync(PostgresqlDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken token, params string[] args)
        {
            string actual = await EngineScript.ExecuteAsync(engine, context, args, token).ConfigureAwait(false);
            Check.Equal(expected, actual, String.Join(" ", args));
        }

        private static async Task<long> CountMemberRowsAsync(ServiceStack stack, string extentId, CancellationToken token)
        {
            PostgresqlMetadataDatabaseDriver pg = (PostgresqlMetadataDatabaseDriver)stack.Db;
            await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT count(*) FROM set_members WHERE extent_id = @eid;", connection))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
        }

        #endregion
    }
}
