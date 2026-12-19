namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Resp;
    using PepperX.Core.Responses;
    using PepperX.Core.Scripting.Functions;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using Test.Shared.Scripting;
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
            { "T-FUNC-20", "Durable only (two nodes)" },
            { "T-FUNC-21", "Durable only (backups and rebuild)" },
            { "T-FUNC-42", "Durable only (two nodes)" },
            { "T-FUNC-43", "Durable only (rebuild)" },
            { "T-FUNC-44", "Durable only (backups)" }
        };

        #endregion

        #region Private-Members

        private static readonly RespCommandTable _Table = new RespCommandTable(RespServerCommandNames.All, DataTypeCommandParser.Specs, null, RespServerCommandNames.Extensions);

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

            Parity(cases, "T-FUNC-06", "Parity: FUNCTION RESTORE and DUMP with Redis's payloads, compressed ones too", @"
a FUNCTION FLUSH
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00o\x18\xba\xea4\xa4m\x80""
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00o\x18\xba\xea4\xa4m\x80""
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00o\x18\xba\xea4\xa4m\x80"" REPLACE
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00o\x18\xba\xea4\xa4m\x80"" append
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00o\x18\xba\xea4\xa4m\x80"" FLUSH
a FUNCTION LIST WITHCODE
a FCALL f 0
a FUNCTION DUMP
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\xf5@A#!lua name=b\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00\xbb\x8c$mh\x8f\x17\xf9"" FLUSH
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00\xfc\x22\xa3h\xd1$\xf6\xcf"" FLUSH
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=b\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00(\xb6=\xef\x8d\x0f\x8c\xb6"" REPLACE
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5\x10#!lua name=q\x0ax x\x11\x00>$E\xf3\xae\x00\xa6/"" FLUSH
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5\x03x x\x11\x00J\x1b\x97\x9cu\xf4\xa4*"" FLUSH
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf6@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00\xac3J]\xf3\x87\xb1\xd8"" FLUSH
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\x00@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00\x01\x8dL`\x8cN\x08M"" FLUSH
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x11\x00o\x18\xba\xea4\xa4m""
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)c\x00i\xea\xb9\x93b`hc"" REPLACE
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5@A#!lua name=a\x0aredis.register_function(\x22f\x22,function() return 1 end)\x09\x00(P\xfc\xb2\x8c)L\x8d"" REPLACE
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\x11\x00\xca!K\xd4\xe3t\xe0f"" FLUSH
a FUNCTION LIST WITHCODE
a FUNCTION RESTORE ""\xf5A\x87#!lua name=big\x0a-- comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment comment \x0aredis.register_function(\x22g\x22,function() return 2 end)\x11\x000\xbdb\xe9\xc6\x15\xb2y""
a FUNCTION LIST WITHCODE
a FCALL g 0
a FUNCTION DUMP
a FUNCTION FLUSH
");
            cases.Add(Pepper("T-FUNC-10", "Every call starts with the library's first local variables", FreshAsync));
            cases.Add(Pepper("T-FUNC-11", "FUNCTION STATS shows a running function and FUNCTION KILL stops it; SCRIPT KILL does not", KillAsync));
            cases.Add(Pepper("T-FUNC-12", "A library that does not end, or uses too much memory, is refused", EndlessLoadAsync));
            cases.Add(Pepper("T-FUNC-13", "Many clients load libraries at the same time and none is lost", ConcurrentAsync));
            cases.Add(Pepper("T-FUNC-20", "A library loaded, replaced, or deleted on one node is so on the other at once", TwoNodesAsync));
            cases.Add(Pepper("T-FUNC-21", "Libraries are in a full backup, and a metadata rebuild puts them back", BackupAsync));
            cases.Add(Pepper("T-FUNC-40", "Descriptions and registered functions count as memory of a library", SizeAsync));
            cases.Add(Pepper("T-FUNC-41", "FUNCTION RESTORE checks the size of a library before it decompresses it, and limits the time of all", RestoreLimitsAsync));
            cases.Add(Pepper("T-FUNC-42", "A library that a node cannot load concerns only its own functions", BrokenAsync));
            cases.Add(Pepper("T-FUNC-43", "The first change after a loss of the database keeps the libraries on the extent volume, and a bad file does not stop a rebuild", LostDatabaseAsync));
            cases.Add(Pepper("T-FUNC-44", "Restoring with Flush a backup without libraries deletes them", FlushAsync));
            cases.Add(Pepper("T-FUNC-45", "Names have a limit, and a command that fails in EXEC has its error in its place", NamesAsync));
            cases.Add(Pepper("T-FUNC-46", "A library logs when it is loaded, with a limit, and not on every call", LogAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-FUNC-30", "T-FUNC-30: Memory mode loads FunctionDirectory, and a bad file stops the start and is named", DirectoryAsync));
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
                if (TestTarget.Current == TestTargetEnum.Memory)
                    Check.Equal("-BUSY Redis is busy running a script. You can only call FUNCTION KILL or SHUTDOWN NOSAVE.\r\n", await killer.CommandAsync("GET", p + "k").ConfigureAwait(false), "a caller that waits for a function");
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

        private static async Task<JsonElement> PostAsync(HttpClient client, string path, string body, HttpStatusCode expected, CancellationToken token)
        {
            using HttpResponseMessage response = await client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"), token).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            Check.Equal(expected, response.StatusCode, path + " " + body + ": " + text);
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }

        private static async Task BackupAsync(RestTestServer server, string p, CancellationToken token)
        {
            string root = String.Empty;
            await using RestTestServer own = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, settings =>
            {
                root = settings.Storage.Disk.RootDirectory;
                TestStorage.ShareAsync(settings, root, token).GetAwaiter().GetResult();
            }, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("FUNCTION", "LOAD", Library("one", "one_f", "return 1")).ConfigureAwait(false);
            await client.CommandAsync("FUNCTION", "LOAD", Library("two", "two_f", "return 2")).ConfigureAwait(false);
            string id = (await PostAsync(own.Client, "/v1.0/backups", "{\"Name\":\"functions\"}", HttpStatusCode.Created, token).ConfigureAwait(false)).GetProperty("Id").GetString()!;
            string restore = "/v1.0/backups/" + id + "/restore";

            Check.Equal(0L, (await PostAsync(own.Client, restore, "{}", HttpStatusCode.OK, token).ConfigureAwait(false)).GetProperty("FunctionLibrariesRestored").GetInt64(), "the same libraries are no conflict");
            await client.CommandAsync("FUNCTION", "DELETE", "two").ConfigureAwait(false);
            Check.Equal(1L, (await PostAsync(own.Client, restore, "{}", HttpStatusCode.OK, token).ConfigureAwait(false)).GetProperty("FunctionLibrariesRestored").GetInt64(), "the deleted one comes back");
            Check.Equal(":2\r\n", await client.CommandAsync("FCALL", "two_f", "0").ConfigureAwait(false), "and runs");

            await client.CommandAsync("FUNCTION", "LOAD", "REPLACE", Library("one", "one_f", "return 11")).ConfigureAwait(false);
            await PostAsync(own.Client, restore, "{}", HttpStatusCode.Conflict, token).ConfigureAwait(false);
            Check.Equal(":11\r\n", await client.CommandAsync("FCALL", "one_f", "0").ConfigureAwait(false), "a conflict changes nothing");
            await PostAsync(own.Client, restore, "{\"Functions\":\"Skip\"}", HttpStatusCode.OK, token).ConfigureAwait(false);
            Check.Equal(":11\r\n", await client.CommandAsync("FCALL", "one_f", "0").ConfigureAwait(false), "skipped");
            await PostAsync(own.Client, restore, "{\"Functions\":\"Replace\"}", HttpStatusCode.OK, token).ConfigureAwait(false);
            Check.Equal(":1\r\n", await client.CommandAsync("FCALL", "one_f", "0").ConfigureAwait(false), "replaced");

            await client.CommandAsync("FUNCTION", "LOAD", "REPLACE", Library("one", "other_f", "return 3")).ConfigureAwait(false);
            await client.CommandAsync("FUNCTION", "LOAD", Library("three", "one_f", "return 33")).ConfigureAwait(false);
            await PostAsync(own.Client, restore, "{\"Functions\":\"Replace\"}", HttpStatusCode.Conflict, token).ConfigureAwait(false);
            await PostAsync(own.Client, restore, "{\"Functions\":\"Flush\"}", HttpStatusCode.OK, token).ConfigureAwait(false);
            Check.Equal("*0\r\n", await client.CommandAsync("FUNCTION", "LIST", "LIBRARYNAME", "three").ConfigureAwait(false), "flushed");
            Check.Equal(":1\r\n", await client.CommandAsync("FCALL", "one_f", "0").ConfigureAwait(false), "flushed and restored");

            await DurableTestHelper.WithFreshDriverAsync(async fresh =>
            {
                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(fresh, root, "rebuild", null, token).ConfigureAwait(false);
                RehydrationReport report = await new RehydrationService(fresh, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, token).ConfigureAwait(false);
                Check.Equal(2L, report.FunctionLibrariesRestored, "restored by the rebuild");
                FunctionLibraryManifest rebuilt = await fresh.Functions!.ReadAsync(String.Empty, token).ConfigureAwait(false);
                Check.Equal(2, rebuilt.Libraries.Count, "libraries");
                Check.Equal(Library("one", "one_f", "return 1"), Encoding.UTF8.GetString(rebuilt.Libraries[0].Code), "code");
                report = await new RehydrationService(fresh, storage).RehydrateAsync(RehydrationModeEnum.Repair, token).ConfigureAwait(false);
                Check.Equal(0L, report.FunctionLibrariesRestored, "a scope that the database knows is left alone");
            }, token).ConfigureAwait(false);
        }

        private static async Task SizeAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.MaxCacheBytes = 4 * 1024 * 1024, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            string large = await client.CommandAsync("FUNCTION", "LOAD", "#!lua name=large\nredis.register_function{function_name='large_f', description=('x'):rep(3000000), callback=function() end}").ConfigureAwait(false);
            Check.True(large.StartsWith("-ERR there is no room for another library", StringComparison.Ordinal), "a long description: " + large);
            string many = await client.CommandAsync("FUNCTION", "LOAD", "#!lua name=many\nfor i = 1, 20000 do redis.register_function('f' .. i, function() end) end").ConfigureAwait(false);
            Check.True(many.StartsWith("-ERR there is no room for another library", StringComparison.Ordinal), "many functions: " + many);
            Check.Equal("$3\r\none\r\n", await client.CommandAsync("FUNCTION", "LOAD", Library("one", "one_f", "return 1")).ConfigureAwait(false), "an ordinary one");
        }

        private static byte[] Payload(Action<RdbWriter> write)
        {
            RdbWriter writer = new RdbWriter();
            write(writer);
            return new RdbValueCodec().AppendFooter(writer.ToArray());
        }

        private static async Task RestoreLimitsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            byte[] large = Encoding.UTF8.GetBytes("#!lua name=bomb\n--" + new string('x', 50_000_000));
            byte[] bomb = Payload(writer =>
            {
                writer.WriteByte(245);
                writer.WriteString(large);
            });
            Check.True(bomb.Length < 5_000_000, "the payload is compressed: " + bomb.Length);
            byte[] function = Encoding.ASCII.GetBytes("FUNCTION");
            byte[] restore = Encoding.ASCII.GetBytes("RESTORE");
            string refused = await client.CommandAsync(new byte[][] { function, restore, bomb }).ConfigureAwait(false);
            Check.Equal("-ERR the library has " + large.Length + " bytes; the limit is 1048576 (Resp.Scripting.MaxScriptBytes)\r\n", refused, "refused by its length");

            byte[] slow = Payload(writer =>
            {
                for (int i = 0; i < 60; i++)
                {
                    writer.WriteByte(245);
                    writer.WriteString(Encoding.UTF8.GetBytes("#!lua name=slow" + i + "\nlocal n = 0 for i = 1, 6000000 do n = n + 1 end redis.register_function('slow_f" + i + "', function() end)"));
                }
            });
            await using RestTestServer own = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.MaxDurationMs = 300, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            string late = await other.CommandAsync(new byte[][] { function, restore, slow }).ConfigureAwait(false);
            Check.True(late.Contains("timeout", StringComparison.Ordinal), late);
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(3), "one limit for all libraries: " + watch.Elapsed);
            Check.Equal("*0\r\n", await other.CommandAsync("FUNCTION", "LIST").ConfigureAwait(false), "nothing is restored");
        }

        private static async Task BrokenAsync(RestTestServer server, string p, CancellationToken token)
        {
            await DurableTestHelper.WithFreshDriverAsync(async fresh =>
            {
                // What is stored can be unusable for this node: by its own settings, by its speed, or because it is damaged.
                List<FunctionLibraryRecord> stored = new List<FunctionLibraryRecord>
                {
                    new FunctionLibraryRecord { Name = "bad", Functions = new List<string> { "bad_f" }, Code = Encoding.UTF8.GetBytes("#!lua name=bad\nnot lua") },
                    new FunctionLibraryRecord { Name = "good", Functions = new List<string> { "good_f" }, Code = Encoding.UTF8.GetBytes(Library("good", "good_f", "return 7")) },
                    new FunctionLibraryRecord { Name = "twice", Functions = new List<string> { "good_f", "twice_f" }, Code = Encoding.UTF8.GetBytes("#!lua name=twice\nredis.register_function('good_f', function() return 8 end) redis.register_function('twice_f', function() return 9 end)") }
                };
                Check.True(await fresh.Functions!.ChangeAsync(String.Empty, 0, Array.Empty<string>(), stored, null, token).ConfigureAwait(false), "stored");
                FunctionService service = NewService(fresh.Functions, null);
                ScriptLimits limits = new ScriptLimits();
                FunctionCatalog catalog = await service.CurrentAsync(String.Empty, token).ConfigureAwait(false);
                Check.Equal(3, catalog.Libraries.Count, "all are known");
                Check.True(await service.FindAsync(String.Empty, catalog, "GOOD_F", limits, token).ConfigureAwait(false) != null, "another library works");
                Check.True(await service.FindAsync(String.Empty, catalog, "twice_f", limits, token).ConfigureAwait(false) != null, "one with a function that is taken works");
                Check.True(await service.FindAsync(String.Empty, catalog, "none", limits, token).ConfigureAwait(false) == null, "unknown");
                string message = String.Empty;
                try
                {
                    await service.FindAsync(String.Empty, catalog, "bad_f", limits, token).ConfigureAwait(false);
                }
                catch (CommandException e)
                {
                    message = e.Message;
                }
                Check.True(message.StartsWith("ERR this node cannot load the function library 'bad': Error compiling function", StringComparison.Ordinal), message);
                Check.True((await service.CurrentAsync(String.Empty, token).ConfigureAwait(false)).Libraries["good"].Code != null, "compiled once");
                await service.ChangeAsync(String.Empty, current => current.Without("bad"), token).ConfigureAwait(false);
                Check.Equal(2, (await fresh.Functions.ReadAsync(String.Empty, token).ConfigureAwait(false)).Libraries.Count, "and can be deleted");
                await service.ChangeAsync(String.Empty, current => current.Cleared(), token).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, token).ConfigureAwait(false);
            using RespPushClient a = await ConnectAsync(cluster.RespPortA, token).ConfigureAwait(false);
            using RespPushClient b = await ConnectAsync(cluster.RespPortB, token).ConfigureAwait(false);
            await a.CommandAsync("FUNCTION", "LOAD", "#!lua name=listed\nredis.register_function{function_name='listed_f', description='what', callback=function() return 1 end, flags={'no-writes'}}").ConfigureAwait(false);
            Check.Equal(await a.CommandAsync("FUNCTION", "LIST", "WITHCODE").ConfigureAwait(false), await b.CommandAsync("FUNCTION", "LIST", "WITHCODE").ConfigureAwait(false), "a node that never used the library lists it in full");
            Check.Equal(await a.CommandAsync("FUNCTION", "DUMP").ConfigureAwait(false), await b.CommandAsync("FUNCTION", "DUMP").ConfigureAwait(false), "dump");
        }

        private static FunctionService NewService(IFunctionMethods store, IExtentStorageDriver? storage)
        {
            ScriptHost host = new ScriptHost(_Table, new TestScriptServer(), "8.12.1", 2);
            return new FunctionService(host, new ScriptingSettings(), store, storage);
        }

        private static async Task LostDatabaseAsync(RestTestServer server, string p, CancellationToken token)
        {
            string root = StorageTestHelper.NewRoot();
            try
            {
                FunctionLibraryManifest kept = new FunctionLibraryManifest { Scope = String.Empty, Epoch = 9 };
                foreach (string name in new string[] { "one", "two", "three" })
                    kept.Libraries.Add(new FunctionLibraryRecord { Name = name, Functions = new List<string> { name + "_f" }, Code = Encoding.UTF8.GetBytes(Library(name, name + "_f", "return 1")) });
                await DurableTestHelper.WithFreshDriverAsync(async lost =>
                {
                    await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(lost, root, "before", null, token).ConfigureAwait(false);
                    for (int i = 0; i < 5; i++) await storage.WriteFunctionManifestAsync(kept, token).ConfigureAwait(false);
                }, token).ConfigureAwait(false);

                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(fresh, root, "after", null, token).ConfigureAwait(false);
                    Check.True((await storage.RebuildAsync(true, token).ConfigureAwait(false)).Extents > 0, "the manifest is found again");
                    FunctionService service = NewService(fresh.Functions!, storage);
                    List<FunctionLibrary> added = new List<FunctionLibrary> { await service.CompileAsync(Encoding.UTF8.GetBytes(Library("one", "one_f", "return 11")), new ScriptLimits(), token).ConfigureAwait(false) };
                    await service.ChangeAsync(String.Empty, current => current.With(added, true), token).ConfigureAwait(false);
                    FunctionLibraryManifest after = await fresh.Functions!.ReadAsync(String.Empty, token).ConfigureAwait(false);
                    Check.Equal(3, after.Libraries.Count, "the others are still there");
                    Check.True(after.Epoch > 9, "a later epoch");
                    Check.Equal(after.Epoch, (await storage.ReadFunctionManifestAsync(String.Empty, token).ConfigureAwait(false))!.Epoch, "on the volume too, as the newest");
                }, token).ConfigureAwait(false);

                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(fresh, root, "again", null, token).ConfigureAwait(false);
                    RehydrationReport report = await new RehydrationService(fresh, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, token).ConfigureAwait(false);
                    Check.Equal(3L, report.FunctionLibrariesRestored, "restored");
                }, token).ConfigureAwait(false);
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
            }
        }

        private static async Task FlushAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, null, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            string id = (await PostAsync(own.Client, "/v1.0/backups", "{\"Name\":\"empty\"}", HttpStatusCode.Created, token).ConfigureAwait(false)).GetProperty("Id").GetString()!;
            await client.CommandAsync("FUNCTION", "LOAD", Library("later", "later_f", "return 1")).ConfigureAwait(false);
            await PostAsync(own.Client, "/v1.0/backups/" + id + "/restore", "{}", HttpStatusCode.OK, token).ConfigureAwait(false);
            Check.Equal(":1\r\n", await client.CommandAsync("FCALL", "later_f", "0").ConfigureAwait(false), "Append keeps it");
            await PostAsync(own.Client, "/v1.0/backups/" + id + "/restore", "{\"Functions\":\"Flush\"}", HttpStatusCode.OK, token).ConfigureAwait(false);
            Check.Equal("*0\r\n", await client.CommandAsync("FUNCTION", "LIST").ConfigureAwait(false), "Flush deletes it");
        }

        private static async Task NamesAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            const string error = "ERR the name of a library or function may have at most 1024 characters";
            string name = new string('n', 1025);
            Check.Equal("-" + error + "\r\n", await client.CommandAsync("FUNCTION", "LOAD", Library(name, "f", "return 1")).ConfigureAwait(false), "a library");
            string function = await client.CommandAsync("FUNCTION", "LOAD", Library("names", name, "return 1")).ConfigureAwait(false);
            Check.True(function.Contains(error, StringComparison.Ordinal), "a function: " + function);
            StringBuilder random = new StringBuilder();
            for (int i = 0; i < 1024; i++) random.Append((char)('a' + Random.Shared.Next(26)));
            Check.True((await client.CommandAsync("FUNCTION", "LOAD", Library(random.ToString(), "names_f", "return 1")).ConfigureAwait(false)).StartsWith("$1024\r\n", StringComparison.Ordinal), "the longest one");
            await client.CommandAsync("FUNCTION", "DELETE", random.ToString()).ConfigureAwait(false);

            await client.CommandAsync("MULTI").ConfigureAwait(false);
            await client.CommandAsync("SET", p + "a", "1").ConfigureAwait(false);
            await client.CommandAsync("FUNCTION", "LOAD", Library(name, "f", "return 1")).ConfigureAwait(false);
            await client.CommandAsync("SET", p + "b", "1").ConfigureAwait(false);
            Check.Equal("*3\r\n+OK\r\n-" + error + "\r\n+OK\r\n", await client.CommandAsync("EXEC").ConfigureAwait(false), "EXEC");
        }

        private static async Task LogAsync(RestTestServer server, string p, CancellationToken token)
        {
            TestScriptServer log = new TestScriptServer();
            ScriptHost host = new ScriptHost(_Table, log, "8.12.1", 2);
            byte[] source = Encoding.UTF8.GetBytes("#!lua name=noisy\nfor i = 1, 200 do redis.log(3, 'loaded') end redis.register_function('f', function() redis.log(3, 'called') end)");
            FunctionLibrary library = await host.CompileLibraryAsync(source, FunctionLibraryHeader.Parse(source), new ScriptLimits(), false, token).ConfigureAwait(false);
            Check.Equal(50, log.Messages.Count, "the limit");
            await host.CompileLibraryAsync(source, FunctionLibraryHeader.Parse(source), new ScriptLimits(), true, token).ConfigureAwait(false);
            Check.Equal(50, log.Messages.Count, "a stored library is silent");
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            TestDatabases databases = new TestDatabases();
            await host.ExecuteAsync(engine, new ScriptCall(library.Functions["f"], databases.Context(0)), token).ConfigureAwait(false);
            Check.Equal(51, log.Messages.Count, "a call logs only what the function says");
        }

        private static async Task DirectoryAsync(CancellationToken token)
        {
            string directory = Path.Combine(Path.GetTempPath(), "pepperx-functions-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                await File.WriteAllTextAsync(Path.Combine(directory, "a.lua"), Library("dir_a", "dir_f", "return 'from a file'"), token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(directory, "readme.txt"), "not a library", token).ConfigureAwait(false);
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, settings => settings.Resp.Scripting.FunctionDirectory = directory, token).ConfigureAwait(false))
                {
                    using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
                    Check.Equal("$11\r\nfrom a file\r\n", await client.CommandAsync("FCALL", "dir_f", "0").ConfigureAwait(false), "loaded at start");
                }

                await File.WriteAllTextAsync(Path.Combine(directory, "b.lua"), "#!lua name=dir_b\nbad bad", token).ConfigureAwait(false);
                string message = String.Empty;
                try
                {
                    await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, settings => settings.Resp.Scripting.FunctionDirectory = directory, token).ConfigureAwait(false);
                }
                catch (InvalidOperationException e)
                {
                    message = e.Message;
                }
                Check.True(message.Contains("b.lua", StringComparison.Ordinal) && message.Contains("Error compiling function", StringComparison.Ordinal), "the start fails and names the file: " + message);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        #endregion
    }
}
