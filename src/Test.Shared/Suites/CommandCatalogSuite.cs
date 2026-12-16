namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using PepperX.Server.Api.Resp;
    using Touchstone.Core;

    /// <summary>
    /// The public command catalog in PepperX.Core (archive/WARDEN_PLAN.md P3): it lists exactly the commands a node's RESP
    /// command table serves, classifies every one of them, finds key positions, and looks names up without
    /// allocating.
    /// </summary>
    public static class CommandCatalogSuite
    {
        private const string Suite = "CommandCatalog";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                Suite,
                "Command catalog in PepperX.Core",
                new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(Suite, "SameAsRespTable", "The catalog and a live node's RESP command table (COMMAND LIST, COMMAND COUNT) list the same commands", async ct =>
                    {
                        RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct);
                        await using (server)
                        {
                            using (RawResp client = await MemoryRespServer.ConnectAsync(server, ct))
                            {
                                CommandReply list = RespReplyReader.Parse(Encoding.Latin1.GetBytes(await client.CommandAsync("COMMAND", "LIST")));
                                SortedSet<string> served = new SortedSet<string>(StringComparer.Ordinal);
                                foreach (CommandReply item in list.Items!) served.Add(item.AsString()!.ToLowerInvariant());

                                SortedSet<string> catalog = new SortedSet<string>(StringComparer.Ordinal);
                                foreach (RespCommandSpec spec in DataTypeCommandCatalog.AllWithSubcommands) catalog.Add(spec.Name.ToLowerInvariant());

                                List<string> missing = served.Except(catalog).ToList();
                                List<string> extra = catalog.Except(served).ToList();
                                Check.Equal(0, missing.Count, "served but not in the catalog: " + String.Join(", ", missing));
                                Check.Equal(0, extra.Count, "in the catalog but not served: " + String.Join(", ", extra));

                                string count = await client.CommandAsync("COMMAND", "COUNT");
                                Check.Equal(":" + DataTypeCommandCatalog.All.Count + "\r\n", count, "COMMAND COUNT equals the catalog's top-level count");
                            }
                        }
                    }),

                    new TestCaseDescriptor(Suite, "CoversBothSources", "Every data-type spec and every connection and server command is in the catalog, and nothing else is", ct =>
                    {
                        HashSet<string> expected = new HashSet<string>(StringComparer.Ordinal);
                        foreach (DataTypeCommandSpec spec in DataTypeCommandParser.Specs) expected.Add(spec.Name.ToLowerInvariant());
                        foreach (DataTypeCommandSpec spec in PepperX.Core.Scripting.ScriptCommandParser.Specs) expected.Add(spec.Name.ToLowerInvariant());
                        foreach (string name in RespServerCommandNames.All.Keys) expected.Add(name);
                        HashSet<string> actual = new HashSet<string>(StringComparer.Ordinal);
                        foreach (RespCommandSpec spec in DataTypeCommandCatalog.All) actual.Add(spec.Name);
                        Check.True(expected.SetEquals(actual), "top-level names; missing " + String.Join(", ", expected.Except(actual)) + "; extra " + String.Join(", ", actual.Except(expected)));
                        Check.True(Object.ReferenceEquals(RespServerCommands.Names, RespServerCommandNames.All), "PepperX.Server serves the Core list of server commands");

                        foreach (DataTypeCommandSpec spec in DataTypeCommandParser.Specs)
                        {
                            Check.True(DataTypeCommandCatalog.TryGet(spec.Name, out DataTypeCommandSpec? found), "data-type lookup of " + spec.Name);
                            Check.True(Object.ReferenceEquals(spec, found), "same data-type spec for " + spec.Name);
                        }
                        foreach (string name in RespServerCommandNames.All.Keys)
                        {
                            Check.True(DataTypeCommandCatalog.TryGet(name, out RespCommandSpec? entry), "lookup of " + name);
                            Check.True(entry!.IsServerCommand, name + " is answered by the RESP layer");
                            Check.False(DataTypeCommandCatalog.TryGet(name, out DataTypeCommandSpec? _), name + " has no data-type spec");
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "Classification", "Read-only, write, container-wide, blocking, and connection commands are told apart", ct =>
                    {
                        RespCommandSpec get = Get("GET");
                        Check.True(get.IsReadOnly && !get.IsWrite, "GET is read-only");
                        Check.True((get.CommandFlags & DataTypeCommandFlagsEnum.ReadOnly) != 0, "GET carries ReadOnly");

                        RespCommandSpec set = Get("set");
                        Check.True(set.IsWrite && set.IsDenyOom && !set.IsReadOnly, "SET writes and is denyoom");
                        Check.True((set.CommandFlags & DataTypeCommandFlagsEnum.Write) != 0, "SET carries Write");

                        foreach (string name in new string[] { "FLUSHALL", "FLUSHDB" })
                        {
                            RespCommandSpec flush = Get(name);
                            Check.True((flush.CommandFlags & DataTypeCommandFlagsEnum.ContainerWide) != 0, name + " is container-wide");
                            Check.True((flush.CommandFlags & DataTypeCommandFlagsEnum.Write) != 0, name + " writes");
                        }
                        Check.True((Get("KEYS").CommandFlags & DataTypeCommandFlagsEnum.ContainerWide) != 0, "KEYS is container-wide");
                        Check.True((Get("BLPOP").CommandFlags & DataTypeCommandFlagsEnum.Blocking) != 0, "BLPOP blocks");

                        foreach (string name in new string[] { "PING", "SELECT", "HELLO", "AUTH", "MULTI", "EXEC", "SUBSCRIBE", "CLIENT", "CONFIG", "INFO" })
                        {
                            RespCommandSpec spec = Get(name);
                            Check.True(spec.IsServerCommand, name + " is a server command");
                            Check.True(spec.DataTypeSpec == null, name + " has no data-type spec");
                            Check.True(spec.FromRedis, name + " has Redis's metadata");
                        }
                        Check.True((Get("PING").CommandFlags & (DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.ReadOnly)) == 0, "PING neither reads nor writes data");
                        Check.True((Get("PUBLISH").CommandFlags & DataTypeCommandFlagsEnum.Fast) != 0, "PUBLISH carries Redis's fast flag");

                        Check.True(DataTypeCommandCatalog.TryResolve("CLIENT"u8, "list"u8, out RespCommandSpec? clientList), "CLIENT LIST resolves");
                        Check.Equal("client|list", clientList!.Name, "subcommand chosen");
                        Check.True(DataTypeCommandCatalog.TryResolve("config"u8, "SET"u8, out RespCommandSpec? configSet), "CONFIG SET resolves");
                        Check.Equal("config|set", configSet!.Name, "subcommand chosen ignoring case");
                        Check.True(DataTypeCommandCatalog.TryResolve("XGROUP"u8, "CREATE"u8, out RespCommandSpec? xgroupCreate), "XGROUP CREATE resolves");
                        Check.Equal("xgroup|create", xgroupCreate!.Name, "data-type subcommand chosen");
                        Check.True(xgroupCreate.IsWrite, "XGROUP CREATE writes");
                        Check.True(DataTypeCommandCatalog.TryResolve("ft.config"u8, "get"u8, out RespCommandSpec? ftConfigGet), "FT.CONFIG GET resolves");
                        Check.True(String.Equals("ft.config|get", ftConfigGet!.Name, StringComparison.OrdinalIgnoreCase), "module subcommand chosen ignoring case");
                        Check.True(DataTypeCommandCatalog.TryResolve("CLIENT"u8, "nonsense"u8, out RespCommandSpec? clientOnly), "an unknown subcommand still finds the command");
                        Check.Equal("client", clientOnly!.Name, "falls back to the parent");
                        Check.True(DataTypeCommandCatalog.TryResolve("GET"u8, "k"u8, out RespCommandSpec? getOnly) && getOnly!.Name == "get", "a command without subcommands ignores the second argument");
                        Check.False(DataTypeCommandCatalog.TryResolve("NOSUCHCOMMAND"u8, ReadOnlySpan<byte>.Empty, out RespCommandSpec? _), "unknown command");

                        Check.False(DataTypeCommandCatalog.TryGet("NOSUCHCOMMAND", out RespCommandSpec? _), "unknown name");
                        Check.False(DataTypeCommandCatalog.TryGet(String.Empty, out RespCommandSpec? _), "empty name");
                        Check.False(DataTypeCommandCatalog.TryGet(ReadOnlySpan<byte>.Empty, out RespCommandSpec? _), "empty bytes");
                        Check.True(DataTypeCommandCatalog.TryGet("GeT"u8, out RespCommandSpec? mixed) && mixed!.Name == "get", "bytes lookup ignores case");
                        Check.True(DataTypeCommandCatalog.TryGet("Client|Info", out RespCommandSpec? sub) && sub!.Name == "client|info", "subcommand by full name");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "EveryCommandClassified", "Every command and subcommand has an arity and is a server command, a read, a write, or answered without the engine", ct =>
                    {
                        List<string> unclassified = new List<string>();
                        foreach (RespCommandSpec spec in DataTypeCommandCatalog.AllWithSubcommands)
                        {
                            Check.True(spec.Arity != 0, spec.Name + " has an arity");
                            // A container command (OBJECT, XGROUP, FT.CONFIG) is classified by the subcommand a
                            // request resolves to (TryResolve), not by the parent.
                            if (spec.IsServerCommand || spec.Subcommands.Count > 0) continue;
                            // As in Redis, what EVAL does depends on the script.
                            if (spec.DataTypeSpec != null && spec.DataTypeSpec.Family == DataTypeFamilyEnum.Script) continue;
                            DataTypeCommandFlagsEnum kind = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.NoEngine;
                            if ((spec.CommandFlags & kind) == 0 && !spec.IsWrite && !spec.IsReadOnly) unclassified.Add(spec.Name);
                        }
                        Check.Equal(0, unclassified.Count, "data-type commands that are neither read nor write: " + String.Join(", ", unclassified));
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "KeyPositions", "Key specs find the keys of single-key, multi-key, and keyword commands", ct =>
                    {
                        Check.Equal("1", Keys("GET", "k"), "GET");
                        Check.Equal("1,3,5", Keys("MSET", "a", "1", "b", "2", "c", "3"), "MSET");
                        Check.Equal("1,2", Keys("DEL", "a", "b"), "DEL");
                        Check.Equal("1,2", Keys("RENAME", "a", "b"), "RENAME");
                        Check.Equal("2,3", Keys("SINTERCARD", "2", "a", "b"), "SINTERCARD key count");
                        Check.Equal("1,2", Keys("BLPOP", "a", "b", "0"), "BLPOP");
                        Check.Equal("", Keys("PING"), "PING has no keys");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "LookupsDoNotAllocate", "String and byte lookups allocate nothing once the catalog is built", ct =>
                    {
                        byte[] name = Encoding.ASCII.GetBytes("hgetall");
                        string text = "ZRANGEBYSCORE";
                        Check.True(DataTypeCommandCatalog.TryGet(name, out RespCommandSpec? _), "warm up");
                        Check.True(DataTypeCommandCatalog.TryGet(text, out RespCommandSpec? _), "warm up");
                        Check.True(DataTypeCommandCatalog.TryResolve("CLIENT"u8, "SETNAME"u8, out RespCommandSpec? _), "warm up");
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        int found = 0;
                        for (int i = 0; i < 10000; i++)
                        {
                            if (DataTypeCommandCatalog.TryGet(name, out RespCommandSpec? _)) found++;
                            if (DataTypeCommandCatalog.TryGet(text, out RespCommandSpec? _)) found++;
                            if (DataTypeCommandCatalog.TryResolve("CLIENT"u8, "SETNAME"u8, out RespCommandSpec? _)) found++;
                        }
                        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                        Check.Equal(30000, found, "every lookup found");
                        Check.Equal(0L, allocated, "bytes allocated by 30,000 lookups");
                        return Task.CompletedTask;
                    })
                });
        }

        private static RespCommandSpec Get(string name)
        {
            Check.True(DataTypeCommandCatalog.TryGet(name, out RespCommandSpec? spec), name + " is in the catalog");
            return spec!;
        }

        private static string Keys(params string[] command)
        {
            List<byte[]> args = new List<byte[]>();
            foreach (string a in command) args.Add(Encoding.ASCII.GetBytes(a));
            RespCommandSpec spec = Get(command[0]);
            List<int> indexes = new List<int>();
            foreach (RespKeySpec ks in spec.KeySpecs)
            {
                Check.True(ks.TryFindKeys(args, indexes), "key spec of " + command[0] + " accepts the arguments");
            }
            return String.Join(",", indexes);
        }
    }
}
