namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// <c>FCALL</c>, <c>FCALL_RO</c>, and <c>FUNCTION</c> over RESP (E8), compared with Redis where it can answer the same question.
    /// </summary>
    public static class RespFunctionSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that Memory mode skips.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-FUNC-20", "Durable only (two nodes)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "RespFunction";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            Parity(cases, "T-FUNC-01", "Parity: the first line, register_function, and the globals of a library that loads", @"
a FUNCTION FLUSH
a FUNCTION LOAD """"
a FUNCTION FLUSH
a FUNCTION LOAD ""return 1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=a-b\nreturn 1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=a name=b\nreturn 1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua foo=1\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=a foo=1\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!js name=a\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!LUA name=a\nreturn 1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=\""a\""\nredis.register_function(\""q1\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn 1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nx x""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function()""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(1)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",1)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(1,function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function({},function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() end,1)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""a-b\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() end) redis.register_function(\""f\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() end) redis.register_function(\""F\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\""}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{callback=function() end}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=1,callback=function() end}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=1}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,foo=1}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,[1]=1}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,flags=1}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,flags={\""x\""}}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,flags={1}}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,flags={a=\""no-writes\""}}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,description=1}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,description={}}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.call(\""ping\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.pcall(\""ping\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.setresp(3)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.log(1,\""x\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.sha1hex(\""x\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.error_reply(\""x\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.acl_check_cmd(\""ping\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.set_repl(1)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.breakpoint()""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.replicate_commands()""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn redis.REDIS_VERSION""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn math.random()""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn KEYS""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn ARGV""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nx=1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn x""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nerror(\""boom\"")""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nerror({err=\""boom\""})""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nerror({})""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nerror()""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal t=setmetatable({},{__index=function() error(\""z\"") end}) return t.a""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn cjson.encode({1})""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nreturn os.clock()""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\n_G.x=1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nrawset(_G,\""x\"",1)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.x=1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\npcall(redis.register_function,\""f\"") ""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\npcall(redis.register_function,\""f\"") redis.register_function(\""f\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\npcall(error,\""a\"") redis.register_function(\""ok1\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nprint(1)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua NAME=a\nredis.register_function(\""f\"",function() end)""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!js\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!js name=a-b\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!js name=a name=b\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!js foo\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua NAME=a name=b\n""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name={},callback=function() end}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{FUNCTION_NAME=\""f\"",callback=function() end}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() end,flags={\""NO-WRITES\""}}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""a-b\"",callback=function() end,description={}}""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() end) redis.foo=1""
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() end) redis.x()""
a FUNCTION FLUSH
");
            Parity(cases, "T-FUNC-02", "Parity: what a function can do with values that its library kept", @"
a FUNCTION LOAD ""#!lua name=mylib\nlocal r=redis redis.register_function(\""f\"",function() return r.call(\""ping\"") end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal r=redis.register_function r(\""f\"",function() return r(\""g\"",function() end) end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal r=redis r.register_function(\""f\"",function() return r.register_function(\""g\"",function() end) end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal l=redis.log redis.register_function(\""f\"",function() return l(1,\""x\"") end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal s=(\""x\""):upper() redis.register_function(\""f\"",function() return s end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal s=(\""%d\""):rep(2) redis.register_function(\""f\"",function() return s end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nfunction foo() return 1 end redis.register_function(\""f\"",function() return foo() end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function(k,a) k[1]=\""z\"" a.x=1 return k end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() return 1 end,flags={\""no-writes\"",\""no-writes\""},description=\""a\\nb\""}""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function{function_name=\""f\"",callback=function() return 1 end,flags={\""no-writes\"",nil,\""allow-oom\""}}""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(1.5,function() return 1 end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(15,function() return 1 end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal t=nil t.x=1""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nlocal t=1+{}""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function({function_name=\""f\""},function() end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.log(1)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.log(9,\""x\"")""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() return 1 end) redis.register_function(\""f\"",function() return 2 end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() return 1 end) redis.register_function(\""F\"",function() return 2 end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",redis.log)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() return coroutine.wrap(function() return redis.call(\""ping\"") end)() end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() return redis.pcall(\""get\"") end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\r\nredis.register_function(\""f\"",function() return 1 end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua  name=mylib  \nredis.register_function(\""f\"",function() return 1 end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f\"",function() return \""a\\0b\"" end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\nredis.register_function(\""f\"",function() return 1 end)""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!\n""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#! lua name=a\n""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
a FUNCTION LOAD ""#!lua name=\""a\n""
a FUNCTION LIST WITHCODE
a FCALL f 1 {p}k a1
a FCALL F 1 {p}k a1
a FCALL 15 1 {p}k a1
a FUNCTION FLUSH
");
            Parity(cases, "T-FUNC-03", "Parity: FCALL, FCALL_RO, their arguments, and errors", @"
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""g\"",function(keys,args) local t={} for k in pairs(_G) do t[#t+1]=tostring(k) end table.sort(t) local r={} for k in pairs(redis) do r[#r+1]=k end table.sort(r) return table.concat(t,\"" \"")..\"" | \""..table.concat(r,\"" \"") end)\nredis.register_function(\""rf\"",function() return redis.register_function(\""z\"",function() end) end)\nredis.register_function(\""k\"",function() return KEYS end)\nredis.register_function(\""args\"",function(...) return {select(\""#\"",...),...} end)\nredis.register_function(\""err\"",function() return error(\""boom\"") end)\nredis.register_function(\""err2\"",function() error({err=\""MY boom\""}) end)\nredis.register_function(\""err3\"",function() return redis.call(\""foo\"") end)\nredis.register_function(\""err4\"",function() return redis.call(\""set\"") end)\nredis.register_function(\""err5\"",function() return x end)\nredis.register_function(\""err6\"",function() x=1 end)\nredis.register_function(\""r3\"",function() redis.setresp(3) return redis.call(\""hgetall\"",\""nope\"") end)\nredis.register_function(\""w\"",function(k) return redis.call(\""set\"",\""k\"",\""v\"") end)\nredis.register_function{function_name=\""ro\"",callback=function(k) return redis.call(\""set\"",\""k\"",\""v\"") end,flags={\""no-writes\""},description=\""desc\""}\nredis.register_function{function_name=\""fl\"",callback=function(k) return 1 end,flags={\""no-writes\"",\""allow-oom\"",\""allow-stale\"",\""no-cluster\"",\""allow-cross-slot-keys\""}}\nredis.register_function(\""nestl\"",function() return redis.call(\""function\"",\""list\"") end)\nredis.register_function(\""ev\"",function() return redis.call(\""eval\"",\""return 1\"",0) end)\nredis.register_function(\""nothing\"",function() end)\nredis.register_function(\""lg\"",function() redis.log(2,\""hi\"") return redis.sha1hex(\""\"") end)\nredis.register_function(\""mt\"",function() return getmetatable(_G) and 1 or 0 end)\nredis.register_function(\""multi\"",function() return 1,2 end)\nredis.register_function(\""count\"",function() return 1 end)\nredis.register_function(\""nested\"",function() return redis.call(\""fcall\"",\""count\"",0) end)""
a FCALL g 1 {p}a b c
a FCALL rf 1 {p}a b c
a FCALL k 1 {p}a b c
a FCALL args 1 {p}a b c
a FCALL err 1 {p}a b c
a FCALL err2 1 {p}a b c
a FCALL err3 1 {p}a b c
a FCALL err4 1 {p}a b c
a FCALL err5 1 {p}a b c
a FCALL err6 1 {p}a b c
a FCALL r3 1 {p}a b c
a FCALL ro 1 {p}a b c
a FCALL fl 1 {p}a b c
a FCALL nested 1 {p}a b c
a FCALL nestl 1 {p}a b c
a FCALL ev 1 {p}a b c
a FCALL nothing 1 {p}a b c
a FCALL lg 1 {p}a b c
a FCALL mt 1 {p}a b c
a FCALL multi 1 {p}a b c
a FCALL nosuch 1 {p}a b c
a FCALL ARGS 1 {p}a b c
a FCALL Count 1 {p}a b c
a FCALL_RO count 0
a FCALL_RO ro 0
a FCALL_RO fl 0
a FCALL_RO nosuch 0
a FCALL count
a FCALL count x
a FCALL count -1
a FCALL count 2 a
a FCALL nosuch x
a FCALL nosuch -1
a FCALL count """"
a FCALL_RO count 9
a FCALL
a FUNCTION FLUSH
");
            Parity(cases, "T-FUNC-04", "Parity: FUNCTION and its subcommands", @"
a FUNCTION
a FUNCTION LOAD
a FUNCTION LOAD REPLACE
a FUNCTION LOAD x y
a FUNCTION LOAD REPLACE x y
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""f1\"",function() return 1 end)""
a FUNCTION LOAD ""#!lua name=mylib\nredis.register_function(\""zz\"",function() return 1 end)""
a FUNCTION LOAD ""#!lua name=mylib\nx x""
a FUNCTION LOAD ""#!lua name=other\nredis.register_function(\""f1\"",function() return 1 end)""
a FUNCTION LOAD REPLACE ""#!lua name=other\nredis.register_function(\""F1\"",function() return 1 end)""
a FUNCTION LOAD REPLACE ""#!lua name=mylib\nbad bad""
a FCALL f1 0
a FUNCTION LOAD replace REPLACE ""#!lua name=mylib\nredis.register_function(\""f2\"",function() return 1 end)""
a FCALL f1 0
a FCALL f2 0
a FUNCTION STATS
a FUNCTION STATS x
a FUNCTION DELETE nosuch
a FUNCTION DELETE MYLIB
a FUNCTION DELETE
a FUNCTION LIST
a FUNCTION LIST WITHCODE LIBRARYNAME mylib
a FUNCTION LIST LIBRARYNAME MY*
a FUNCTION LIST LIBRARYNAME m?lib WITHCODE
a FUNCTION LIST LIBRARYNAME
a FUNCTION LIST LIBRARYNAME a LIBRARYNAME b
a FUNCTION LIST WITHCODE WITHCODE
a FUNCTION LIST x
a FUNCTION LIST LIBRARYNAME nope
a FUNCTION DUMP
a FUNCTION DUMP x
a FUNCTION LOAD ""#!lua name=MyLib\nredis.register_function(\""f3\"",function() return 1 end)""
a FUNCTION STATS
a FUNCTION DELETE MyLib
a FUNCTION DELETE mylib
a FUNCTION LIST
a FUNCTION DUMP
a FUNCTION KILL
a FUNCTION KILL x
a FUNCTION FLUSH x
a FUNCTION FLUSH SYNC x
a FUNCTION FLUSH ASYNC
a FUNCTION RESTORE
a FUNCTION RESTORE x
a FUNCTION RESTORE x y
a FUNCTION RESTORE x FLUSH z
a FUNCTION RESTORE """"
a FUNCTION HELP
a FUNCTION nosuch
a COMMAND INFO fcall fcall_ro function|load function|restore function|kill
a COMMAND DOCS fcall fcall_ro
a COMMAND GETKEYS fcall f 2 a b c
a COMMAND GETKEYSANDFLAGS fcall_ro f 1 a b
");
            Parity(cases, "T-FUNC-05", "Parity: functions in MULTI", @"
a FUNCTION FLUSH
a MULTI
a FUNCTION LOAD REPLACE ""#!lua name=mylib\nredis.register_function(\""m1\"",function() return 1 end)""
a FCALL m1 0
a FCALL nosuch 0
a FCALL m1 x
a EXEC
a FCALL m1 0
a MULTI
a FUNCTION DELETE mylib
a FCALL m1 0
a EXEC
a MULTI
a FUNCTION LOAD ""#!lua name=mylib\nbad bad""
a FCALL m1 0
a EXEC
a MULTI
a FCALL x
a EXEC
a FUNCTION FLUSH
");

            cases.Add(Pepper("T-FUNC-10", "Every call starts with the library's first local variables", FreshAsync));
            cases.Add(Pepper("T-FUNC-11", "FUNCTION STATS shows a running function and FUNCTION KILL stops it; SCRIPT KILL does not", KillAsync));
            cases.Add(Pepper("T-FUNC-12", "A library that does not end, or uses too much memory, is refused", EndlessLoadAsync));
            cases.Add(Pepper("T-FUNC-13", "Many clients load libraries at the same time and none is lost", ConcurrentAsync));
            cases.Add(Pepper("T-FUNC-20", "A library loaded, replaced, or deleted on one node is so on the other at once", TwoNodesAsync));
            return new TestSuiteDescriptor(SuiteId, "Functions over RESP", cases);
        }

        #endregion

        #region Private-Methods

        private static void Parity(List<TestCaseDescriptor> cases, string id, string name, string script)
        {
            cases.Add(MultiConnectionScript.Case(SuiteId, id, id + ": " + name, script));
        }

        private static TestCaseDescriptor Pepper(string id, string name, Func<RestTestServer, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await body(server, "func" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":", ct).ConfigureAwait(false);
            }, skipReason: skip);
        }

        private static async Task<RespPushClient> ConnectAsync(int port, CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "9").ConfigureAwait(false);
            return client;
        }

        private static string Library(string name, string function, string body)
        {
            return "#!lua name=" + name + "\nredis.register_function('" + function + "', function(keys, args) " + body + " end)";
        }

        private static async Task FreshAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            Check.Equal("$5\r\nfresh\r\n", await client.CommandAsync("FUNCTION", "LOAD", "REPLACE", "#!lua name=fresh\nlocal n = 0 local t = {} redis.register_function('fresh_f', function() n = n + 1 t[#t + 1] = n return {n, #t} end)").ConfigureAwait(false), "load");
            for (int i = 0; i < 3; i++) Check.Equal("*2\r\n:1\r\n:1\r\n", await client.CommandAsync("FCALL", "fresh_f", "0").ConfigureAwait(false), "call " + i);
            Check.Equal("+OK\r\n", await client.CommandAsync("FUNCTION", "DELETE", "fresh").ConfigureAwait(false), "delete");
        }

        private static async Task KillAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient runner = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using RespPushClient killer = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await killer.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "200").ConfigureAwait(false);
            try
            {
                await killer.CommandAsync("FUNCTION", "LOAD", "REPLACE", Library("spins", "Spin", "while true do end")).ConfigureAwait(false);
                await runner.SendAsync("FCALL", "spin", "1", p + "k", "arg").ConfigureAwait(false);
                await Task.Delay(600, token).ConfigureAwait(false);
                string stats = await killer.CommandAsync("FUNCTION", "STATS").ConfigureAwait(false);
                Check.True(stats.Contains("$4\r\nname\r\n$4\r\nSpin\r\n$7\r\ncommand\r\n*5\r\n$5\r\nFCALL\r\n", StringComparison.Ordinal), stats);
                Check.True((await killer.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), "SCRIPT KILL leaves functions alone");
                Check.Equal("+OK\r\n", await killer.CommandAsync("FUNCTION", "KILL").ConfigureAwait(false), "kill");
                Check.Equal("-ERR Script killed by user with SCRIPT KILL... script: Spin, on @user_function:2.\r\n", await runner.ReadAsync().ConfigureAwait(false), "the function's reply");
                Check.True((await killer.CommandAsync("FUNCTION", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), "nothing left");
            }
            finally
            {
                await killer.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "5000").ConfigureAwait(false);
                await killer.CommandAsync("FUNCTION", "DELETE", "spins").ConfigureAwait(false);
            }
        }

        private static async Task EndlessLoadAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            Check.Equal("-ERR Error registering functions: ERR FUNCTION LOAD timeout\r\n", await client.CommandAsync("FUNCTION", "LOAD", "#!lua name=endless\nwhile true do end").ConfigureAwait(false), "endless");
            string many = await client.CommandAsync("FUNCTION", "LOAD", "#!lua name=many\nlocal i = 0 while true do i = i + 1 redis.register_function('f' .. i, function() return i end) end").ConfigureAwait(false);
            Check.True(many.StartsWith("-ERR Error registering functions: ERR ", StringComparison.Ordinal), many);
            string large = await client.CommandAsync("FUNCTION", "LOAD", "#!lua name=large\nlocal s = ('x'):rep(1000000) local t = {} local i = 0 while true do i = i + 1 t[i] = s .. i end").ConfigureAwait(false);
            Check.True(large.StartsWith("-ERR Error registering functions: ERR ", StringComparison.Ordinal), large);
            Check.Equal("*0\r\n", await client.CommandAsync("FUNCTION", "LIST", "LIBRARYNAME", "endless").ConfigureAwait(false), "nothing stored");
        }

        private static async Task ConcurrentAsync(RestTestServer server, string p, CancellationToken token)
        {
            const int clients = 8;
            const int each = 5;
            List<Task> tasks = new List<Task>();
            for (int c = 0; c < clients; c++)
            {
                string prefix = "par_" + c + "_";
                tasks.Add(Task.Run(async () =>
                {
                    using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
                    for (int i = 0; i < each; i++)
                    {
                        string name = prefix + i;
                        string reply = await client.CommandAsync("FUNCTION", "LOAD", Library(name, name, "return 7")).ConfigureAwait(false);
                        Check.True(reply.StartsWith("$", StringComparison.Ordinal), reply);
                        Check.Equal(":7\r\n", await client.CommandAsync("FCALL", name, "0").ConfigureAwait(false), name);
                    }
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            using RespPushClient last = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string list = await last.CommandAsync("FUNCTION", "LIST", "LIBRARYNAME", "par_*").ConfigureAwait(false);
            Check.True(list.StartsWith("*" + (clients * each) + "\r\n", StringComparison.Ordinal), list);
            await last.CommandAsync("FUNCTION", "FLUSH").ConfigureAwait(false);
        }

        private static async Task TwoNodesAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, token).ConfigureAwait(false);
            using RespPushClient a = await ConnectAsync(cluster.RespPortA, token).ConfigureAwait(false);
            using RespPushClient b = await ConnectAsync(cluster.RespPortB, token).ConfigureAwait(false);
            for (int i = 0; i < 25; i++)
            {
                await a.CommandAsync("FUNCTION", "LOAD", "REPLACE", Library("nodes", "nodes_f", "return " + i)).ConfigureAwait(false);
                Check.Equal(":" + i + "\r\n", await b.CommandAsync("FCALL", "nodes_f", "0").ConfigureAwait(false), "replaced " + i);
            }
            Check.Equal("+OK\r\n", await b.CommandAsync("FUNCTION", "DELETE", "nodes").ConfigureAwait(false), "delete");
            Check.Equal("-ERR Function not found\r\n", await a.CommandAsync("FCALL", "nodes_f", "0").ConfigureAwait(false), "deleted");
        }

        #endregion
    }
}
