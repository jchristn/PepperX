namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-CMN: the shared argument conversions, the unknown-command and arity errors, and the command table
    /// against Redis's own <c>COMMAND INFO</c>.
    /// </summary>
    internal static class CommonParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-CMN-01", "string2ll accepts and rejects exactly Redis's integers", () =>
            {
                string[] good = new string[] { "0", "1", "-1", "9223372036854775807", "-9223372036854775808", "10", "123456789" };
                long[] values = new long[] { 0, 1, -1, Int64.MaxValue, Int64.MinValue, 10, 123456789 };
                for (int i = 0; i < good.Length; i++)
                {
                    long v;
                    Check.True(CommandArguments.TryParseLong(Encoding.ASCII.GetBytes(good[i]), out v), "accepts " + good[i]);
                    Check.Equal(values[i], v, "value of " + good[i]);
                }
                string[] bad = new string[] { "", "-", "+1", " 1", "1 ", "01", "-0", "00", "9223372036854775808", "-9223372036854775809", "1.0", "1e3", "0x10", "abc", "123456789012345678901" };
                foreach (string b in bad)
                {
                    long v;
                    Check.False(CommandArguments.TryParseLong(Encoding.ASCII.GetBytes(b), out v), "rejects '" + b + "'");
                }
            }));

            cases.Add(ParserKit.Fixed("T-PRS-CMN-02", "string2ull for cursors", () =>
            {
                ulong v;
                Check.True(CommandArguments.TryParseUnsigned(Encoding.ASCII.GetBytes("18446744073709551615"), out v) && v == UInt64.MaxValue, "max");
                Check.True(CommandArguments.TryParseUnsigned(Encoding.ASCII.GetBytes("0"), out v) && v == 0, "zero");
                Check.False(CommandArguments.TryParseUnsigned(Encoding.ASCII.GetBytes("-1"), out v), "negative");
                Check.False(CommandArguments.TryParseUnsigned(Encoding.ASCII.GetBytes("18446744073709551616"), out v), "overflow");
                Check.False(CommandArguments.TryParseUnsigned(Encoding.ASCII.GetBytes("abc"), out v), "text");
                Check.False(CommandArguments.TryParseUnsigned(Encoding.ASCII.GetBytes(""), out v), "empty");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-CMN-03", "Unknown commands, case-insensitive names, and table integrity", () =>
            {
                ParserKit.Error("ERR unknown command 'nosuchcmd', with args beginning with: 'a' 'b' ", "nosuchcmd", "a", "b");
                ParserKit.Error("ERR unknown command 'nosuchcmd'", "nosuchcmd");
                DataTypeCommandSpec? spec;
                Check.True(DataTypeCommandParser.TryGetSpec("pfadd", out spec) && spec != null && spec.Name == "PFADD", "lookup ignores case");
                Check.False(DataTypeCommandParser.TryGetSpec("PING", out spec), "PING is not a data-type command");
                HashSet<string> names = new HashSet<string>();
                foreach (DataTypeCommandSpec s in DataTypeCommandParser.Specs)
                {
                    Check.True(names.Add(s.Name), "unique " + s.Name);
                    Check.True(s.IsWrite != ((s.Flags & DataTypeCommandFlagsEnum.ReadOnly) != 0) || s.Subcommands.Count > 0, "write xor readonly for " + s.Name);
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-CMN-04", "Every command's arity and flags match Redis COMMAND INFO", async r =>
            {
                foreach (DataTypeCommandSpec s in DataTypeCommandParser.Specs)
                {
                    await CompareInfo(r, s, s.Name);
                    foreach (DataTypeCommandSpec sub in s.Subcommands) await CompareInfo(r, sub, sub.Name);
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-CMN-05", "Arity errors match Redis for every command", async r =>
            {
                foreach (DataTypeCommandSpec s in DataTypeCommandParser.Specs)
                {
                    if (s.Subcommands.Count > 0)
                    {
                        await r.SameError(s.Name);
                        foreach (DataTypeCommandSpec sub in s.Subcommands)
                        {
                            string[] parts = sub.Name.Split('|');
                            if (sub.Arity > 2 || sub.Arity < -2)
                            {
                                await r.SameError(parts[0], parts[1]);
                            }
                        }
                        continue;
                    }
                    int count = s.Arity > 0 ? s.Arity - 1 : -s.Arity - 1;
                    List<string> args = new List<string> { s.Name };
                    for (int i = 1; i < count; i++) args.Add(r.Key("arity" + i));
                    if (count >= 1) await r.SameError(args.ToArray());
                    if (s.Arity > 0)
                    {
                        List<string> more = new List<string> { s.Name };
                        for (int i = 1; i <= s.Arity; i++) more.Add(r.Key("arity" + i));
                        await r.SameError(more.ToArray());
                    }
                }
            }));
        }

        private static async System.Threading.Tasks.Task CompareInfo(RedisPair r, DataTypeCommandSpec s, string name)
        {
            string info = await r.Run("COMMAND", "INFO", name.ToLowerInvariant());
            string[] lines = info.Split("\r\n");
            Check.True(lines.Length > 6 && lines[1] != "*-1", "Redis knows " + name);
            int arity = Int32.Parse(lines[4].Substring(1), CultureInfo.InvariantCulture);
            Check.Equal(arity, s.Arity, "arity of " + name);
            int flagCount = Int32.Parse(lines[5].Substring(1), CultureInfo.InvariantCulture);
            HashSet<string> flags = new HashSet<string>();
            for (int i = 0; i < flagCount; i++) flags.Add(lines[6 + i].Substring(1));
            Check.Equal(flags.Contains("write"), (s.Flags & DataTypeCommandFlagsEnum.Write) != 0, "write flag of " + name);
            Check.Equal(flags.Contains("readonly"), (s.Flags & DataTypeCommandFlagsEnum.ReadOnly) != 0, "readonly flag of " + name);
            Check.Equal(flags.Contains("denyoom"), (s.Flags & DataTypeCommandFlagsEnum.DenyOom) != 0, "denyoom flag of " + name);
            Check.Equal(flags.Contains("blocking"), (s.Flags & DataTypeCommandFlagsEnum.Blocking) != 0, "blocking flag of " + name);
            Check.Equal(flags.Contains("fast"), (s.Flags & DataTypeCommandFlagsEnum.Fast) != 0, "fast flag of " + name);
            Check.Equal(flags.Contains("movablekeys"), (s.Flags & DataTypeCommandFlagsEnum.MovableKeys) != 0, "movablekeys flag of " + name);
        }
    }
}
