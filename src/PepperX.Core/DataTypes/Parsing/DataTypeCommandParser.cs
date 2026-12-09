namespace PepperX.Core.DataTypes.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The shared data-type command table and parser: turns a command's argument list into a
    /// <see cref="DataTypeCommand"/> with Redis's arity checks, argument rules, and exact error texts. RESP, the
    /// REST command and transaction endpoints, WebSockets, and MCP all parse here, so they accept and reject
    /// exactly the same input. Server, connection, transaction-control, and pub/sub commands are not in this
    /// table; the RESP layer handles them.
    /// </summary>
    public static class DataTypeCommandParser
    {
        #region Public-Members

        /// <summary>
        /// Every data-type command, by family.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs => _Specs;

        #endregion

        #region Private-Members

        private static readonly List<DataTypeCommandSpec> _Specs = BuildSpecs();
        private static readonly Dictionary<string, DataTypeCommandSpec> _ByName = BuildIndex(_Specs);
        private static readonly Dictionary<string, DataTypeCommandSpec>.AlternateLookup<ReadOnlySpan<char>> _ByNameLookup = _ByName.GetAlternateLookup<ReadOnlySpan<char>>();
        private static readonly int _MaxStackNameLength = 64;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find a command by name, ignoring case.
        /// </summary>
        /// <param name="name">Command name.</param>
        /// <param name="spec">Its table entry.</param>
        /// <returns>True when the command is a data-type command.</returns>
        public static bool TryGetSpec(string name, out DataTypeCommandSpec? spec)
        {
            spec = null;
            if (String.IsNullOrEmpty(name)) return false;
            return _ByName.TryGetValue(name, out spec);
        }

        /// <summary>
        /// Find a command by its name's bytes, ignoring case, without allocating for an ASCII name.
        /// </summary>
        /// <param name="name">Command name bytes.</param>
        /// <param name="spec">Its table entry.</param>
        /// <returns>True when the command is a data-type command.</returns>
        public static bool TryGetSpec(ReadOnlySpan<byte> name, out DataTypeCommandSpec? spec)
        {
            spec = null;
            if (name.Length == 0) return false;
            if (name.Length > _MaxStackNameLength) return TryGetSpec(Encoding.UTF8.GetString(name), out spec);
            Span<char> chars = stackalloc char[name.Length];
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] >= 0x80) return TryGetSpec(Encoding.UTF8.GetString(name), out spec);
                chars[i] = (char)name[i];
            }
            return _ByNameLookup.TryGetValue(chars, out spec);
        }

        /// <summary>
        /// Parse a command.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>The parsed command.</returns>
        /// <exception cref="CommandException">Unknown command, wrong arity, or invalid arguments, with Redis's text.</exception>
        public static DataTypeCommand Parse(IReadOnlyList<ReadOnlyMemory<byte>> args)
        {
            return Parse(new CommandArguments(args));
        }

        /// <summary>
        /// Parse a command whose arguments are whole arrays the command may keep (see
        /// <see cref="CommandArguments.OwnsArrays"/>): stored values are taken without a copy.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="ownsArrays">True when nothing else keeps, reuses, or changes the arrays behind the arguments.</param>
        /// <returns>The parsed command.</returns>
        /// <exception cref="CommandException">Unknown command, wrong arity, or invalid arguments, with Redis's text.</exception>
        public static DataTypeCommand Parse(IReadOnlyList<ReadOnlyMemory<byte>> args, bool ownsArrays)
        {
            return Parse(new CommandArguments(args, ownsArrays));
        }

        /// <summary>
        /// Parse a command given as text arguments (UTF-8).
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>The parsed command.</returns>
        public static DataTypeCommand Parse(params string[] args)
        {
            return Parse(CommandArguments.FromStrings(args));
        }

        /// <summary>
        /// Parse a command.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <returns>The parsed command.</returns>
        public static DataTypeCommand Parse(CommandArguments args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            if (args.Count == 0) throw new ArgumentException("A command needs a name.", nameof(args));
            DataTypeCommandSpec? spec;
            if (!TryGetSpec(args.Span(0), out spec) || spec == null)
            {
                List<string> rest = new List<string>();
                for (int i = 1; i < args.Count; i++) rest.Add(args.Text(i));
                throw new CommandException(RedisErrors.UnknownCommand(args.Text(0), rest));
            }
            if (!spec.AcceptsArgumentCount(args.Count))
            {
                // Module commands (vector sets) name themselves in upper case in arity errors.
                if (spec.Family == DataTypeFamilyEnum.VectorSet) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));
                if (spec.Family == DataTypeFamilyEnum.Search) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));
                throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            }
            return spec.Parse(args);
        }

        /// <summary>
        /// Dispatch a container command (<c>XGROUP</c>, <c>XINFO</c>, <c>OBJECT</c>, <c>MEMORY</c>) to its
        /// subcommand, with Redis's unknown-subcommand and subcommand-arity errors.
        /// </summary>
        /// <param name="args">Arguments (index 1 is the subcommand).</param>
        /// <param name="parent">The container command's entry.</param>
        /// <returns>The parsed command.</returns>
        public static DataTypeCommand ParseSubcommand(CommandArguments args, DataTypeCommandSpec parent)
        {
            string full = parent.Name + "|" + args.Text(1).ToUpperInvariant();
            foreach (DataTypeCommandSpec sub in parent.Subcommands)
            {
                if (!String.Equals(sub.Name, full, StringComparison.Ordinal)) continue;
                if (!sub.AcceptsArgumentCount(args.Count))
                {
                    // Query Engine subcommands (FT.CURSOR|READ, FT.CONFIG|GET) name themselves in upper case.
                    if (sub.Family == DataTypeFamilyEnum.Search) throw new CommandException(VectorSetErrors.WrongArity(sub.Name));
                    throw new CommandException(RedisErrors.WrongArgumentCount(sub.Name));
                }
                return sub.Parse(args);
            }
            throw new CommandException(RedisErrors.UnknownSubcommand(args.Text(1), parent.Name));
        }

        /// <summary>
        /// A command answered without the engine (the <c>HELP</c> subcommands).
        /// </summary>
        /// <param name="spec">Table entry.</param>
        /// <param name="reply">The reply.</param>
        /// <returns>The command.</returns>
        public static DataTypeCommand Constant(DataTypeCommandSpec spec, CommandReply reply)
        {
            return new DataTypeCommand<EmptyRequest, OkResult>(spec, new EmptyRequest(),
                (IDataTypeEngine engine, DataTypeContext context, EmptyRequest request, CancellationToken token) => Task.FromResult(new OkResult()),
                (EmptyRequest request, OkResult result, ReplyProtocolEnum protocol) => reply);
        }

        /// <summary>
        /// A <c>HELP</c> reply: an array of simple strings, as Redis's <c>addReplyHelp</c> sends it (a first line
        /// naming the command, the given lines, and a final <c>HELP</c> line).
        /// </summary>
        /// <param name="command">Upper-case parent command.</param>
        /// <param name="lines">Help lines.</param>
        /// <returns>Reply.</returns>
        public static CommandReply HelpReply(string command, IReadOnlyList<string> lines)
        {
            List<CommandReply> items = new List<CommandReply>();
            items.Add(CommandReply.Simple(command + " <subcommand> [<arg> [value] [opt] ...]. Subcommands are:"));
            foreach (string l in lines) items.Add(CommandReply.Simple(l));
            items.Add(CommandReply.Simple("HELP"));
            items.Add(CommandReply.Simple("    Print this help."));
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// A blocking timeout in seconds (Redis <c>getTimeoutFromObjectOrReply</c> with seconds units).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="index">Index of the timeout.</param>
        /// <returns>Seconds (0 means forever).</returns>
        public static double ParseTimeoutSeconds(CommandArguments args, int index)
        {
            double value;
            if (!RedisDouble.TryParseStrict(args.Span(index), out value)) throw new CommandException(RedisErrors.TimeoutNotFloat);
            if (value < 0) throw new CommandException(RedisErrors.TimeoutNegative);
            if (Double.IsInfinity(value) || value * 1000 > Int64.MaxValue / 2) throw new CommandException("ERR timeout is out of range");
            return value;
        }

        #endregion

        #region Private-Methods

        private static List<DataTypeCommandSpec> BuildSpecs()
        {
            List<DataTypeCommandSpec> all = new List<DataTypeCommandSpec>();
            all.AddRange(StringCommandParser.Specs);
            all.AddRange(BitCommandParser.Specs);
            all.AddRange(HyperLogLogCommandParser.Specs);
            all.AddRange(KeyCommandParser.Specs);
            all.AddRange(HashCommandParser.Specs);
            all.AddRange(ListCommandParser.Specs);
            all.AddRange(SetCommandParser.Specs);
            all.AddRange(SortedSetCommandParser.Specs);
            all.AddRange(GeoCommandParser.Specs);
            all.AddRange(StreamCommandParser.Specs);
            all.AddRange(JsonCommandParser.Specs);
            all.AddRange(TimeSeriesCommandParser.Specs);
            all.AddRange(ProbabilisticCommandParser.Specs);
            all.AddRange(VectorSetCommandParser.Specs);
            all.AddRange(PepperX.Core.DataTypes.Rdb.DumpCommandParser.Specs);
            all.AddRange(PepperX.Core.DataTypes.Search.SearchCommandParser.Specs);
            return all;
        }

        private static Dictionary<string, DataTypeCommandSpec> BuildIndex(List<DataTypeCommandSpec> specs)
        {
            Dictionary<string, DataTypeCommandSpec> index = new Dictionary<string, DataTypeCommandSpec>(StringComparer.OrdinalIgnoreCase);
            foreach (DataTypeCommandSpec s in specs) index.Add(s.Name, s);
            return index;
        }

        #endregion
    }
}
