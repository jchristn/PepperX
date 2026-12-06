namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the <c>JSON.*</c> commands into <see cref="DataTypeCommand"/> objects with RedisJSON 8.12.1's arity,
    /// argument rules and error texts. The family is registered in the central <see cref="DataTypeCommandParser"/>
    /// table, so every surface that parses there accepts <c>JSON.*</c>; <see cref="TryParse(CommandArguments, out DataTypeCommand?)"/>
    /// parses this family alone. The commands execute over an engine that implements <see cref="IJsonEngine"/>.
    /// </summary>
    public static class JsonCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The command specifications.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("JSON.GET", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseGet),
            new DataTypeCommandSpec("JSON.SET", -4, DataTypeFamilyEnum.Json, _WriteOom, ParseSet),
            new DataTypeCommandSpec("JSON.MERGE", -4, DataTypeFamilyEnum.Json, _WriteOom, ParseMerge),
            new DataTypeCommandSpec("JSON.MSET", -4, DataTypeFamilyEnum.Json, _WriteOom, ParseMSet),
            new DataTypeCommandSpec("JSON.MGET", -3, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseMGet),
            new DataTypeCommandSpec("JSON.DEL", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseDel),
            new DataTypeCommandSpec("JSON.FORGET", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseDel),
            new DataTypeCommandSpec("JSON.TYPE", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseType),
            new DataTypeCommandSpec("JSON.NUMINCRBY", 4, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseNumber),
            new DataTypeCommandSpec("JSON.NUMMULTBY", 4, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseNumber),
            new DataTypeCommandSpec("JSON.NUMPOWBY", 4, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseNumber),
            new DataTypeCommandSpec("JSON.TOGGLE", 3, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseToggle),
            new DataTypeCommandSpec("JSON.STRAPPEND", -3, DataTypeFamilyEnum.Json, _WriteOom, ParseStrAppend),
            new DataTypeCommandSpec("JSON.STRLEN", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseStrLen),
            new DataTypeCommandSpec("JSON.ARRAPPEND", -3, DataTypeFamilyEnum.Json, _WriteOom, ParseArrAppend),
            new DataTypeCommandSpec("JSON.ARRINDEX", -4, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseArrIndex),
            new DataTypeCommandSpec("JSON.ARRINSERT", -5, DataTypeFamilyEnum.Json, _WriteOom, ParseArrInsert),
            new DataTypeCommandSpec("JSON.ARRLEN", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseArrLen),
            new DataTypeCommandSpec("JSON.ARRPOP", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseArrPop),
            new DataTypeCommandSpec("JSON.ARRTRIM", 5, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseArrTrim),
            new DataTypeCommandSpec("JSON.OBJKEYS", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseObjKeys),
            new DataTypeCommandSpec("JSON.OBJLEN", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseObjLen),
            new DataTypeCommandSpec("JSON.CLEAR", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.Write, ParseClear),
            new DataTypeCommandSpec("JSON.DEBUG", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys, ParseDebug),
            new DataTypeCommandSpec("JSON.RESP", -2, DataTypeFamilyEnum.Json, DataTypeCommandFlagsEnum.ReadOnly, ParseResp)
        };

        /// <summary>
        /// The error for an integer argument that does not parse (RedisJSON sends it without a prefix).
        /// </summary>
        public const string NotIntegerError = "Couldn't parse as integer";

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum _WriteOom = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private const int _GetOptionMaxLength = 8;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a command when it is a <c>JSON.*</c> command.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="command">The parsed command, or null when the name is not a JSON command.</param>
        /// <returns>True when the name is a JSON command.</returns>
        /// <exception cref="CommandException">Wrong arity or invalid arguments (Redis text).</exception>
        public static bool TryParse(CommandArguments args, out DataTypeCommand? command)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            command = null;
            if (args.Count == 0) return false;
            string name = args.Text(0).ToUpperInvariant();
            foreach (DataTypeCommandSpec spec in Specs)
            {
                if (spec.Name != name) continue;
                if (!spec.AcceptsArgumentCount(args.Count)) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
                command = spec.Parse(args);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Parse a JSON command given as text arguments (UTF-8).
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>The parsed command.</returns>
        /// <exception cref="ArgumentException">Not a JSON command.</exception>
        public static DataTypeCommand Parse(params string[] args)
        {
            DataTypeCommand? command;
            if (!TryParse(CommandArguments.FromStrings(args), out command) || command == null) throw new ArgumentException("Not a JSON command.", nameof(args));
            return command;
        }

        #endregion

        #region Private-Methods

        private static IJsonEngine Json(IDataTypeEngine engine)
        {
            IJsonEngine? json = engine as IJsonEngine;
            if (json == null) throw new InvalidOperationException("The engine does not implement IJsonEngine.");
            return json;
        }

        private static DataTypeCommand Command<TRequest>(DataTypeCommandSpec spec, TRequest request, Func<IJsonEngine, DataTypeContext, TRequest, CancellationToken, Task<JsonCommandResult>> run) where TRequest : DataTypeRequest
        {
            return new DataTypeCommand<TRequest, JsonCommandResult>(spec, request, (e, c, r, t) => run(Json(e), c, r, t), JsonReplies.Reply);
        }

        private static CommandException WrongArity(DataTypeCommandSpec spec)
        {
            return new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
        }

        private static long Integer(CommandArguments args, int index)
        {
            long value;
            if (!CommandArguments.TryParseLong(args.Span(index), out value)) throw new CommandException(NotIntegerError);
            return value;
        }

        private static JsonPathRequest KeyPath(CommandArguments args)
        {
            return new JsonPathRequest { Key = args.Key(1), Path = args.Count > 2 ? args.Text(2) : null };
        }

        private static JsonReplyFormatEnum? ReplyFormat(string text)
        {
            switch (text)
            {
                case "STRING": return JsonReplyFormatEnum.String;
                case "STRINGS": return JsonReplyFormatEnum.Strings;
                case "EXPAND1": return JsonReplyFormatEnum.Expand1;
                case "EXPAND": return JsonReplyFormatEnum.Expand;
                default: return null;
            }
        }

        private static void InputFormat(string text)
        {
            if (text == "STRING" || text == "JSON") return;
            if (text == "BSON") throw new CommandException("ERR BSON format is not supported");
            throw new CommandException("ERR wrong format");
        }

        private static DataTypeCommand ParseGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonGetRequest request = new JsonGetRequest { Key = args.Key(1) };
            int i = 2;
            while (i < args.Count && request.DeferredError == null)
            {
                string arg = args.Text(i);
                if (args.Span(i).Length > _GetOptionMaxLength)
                {
                    request.Paths.Add(arg);
                    i++;
                }
                else if (arg.Equals("FORMAT", StringComparison.OrdinalIgnoreCase))
                {
                    if (request.Paths.Count == 0) request.FormatBeforePath = true;
                    if (i + 1 >= args.Count)
                    {
                        request.DeferredError = RedisErrors.WrongArgumentCount(spec.Name);
                        break;
                    }
                    string next = args.Text(i + 1);
                    JsonReplyFormatEnum? format = next.Equals("STRINGS", StringComparison.OrdinalIgnoreCase) ? null : ReplyFormat(next);
                    if (format == null) request.DeferredError = "ERR wrong reply format";
                    else request.Format = format.Value;
                    i += 2;
                }
                else if (arg.Equals("INDENT", StringComparison.OrdinalIgnoreCase) || arg.Equals("NEWLINE", StringComparison.OrdinalIgnoreCase) || arg.Equals("SPACE", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Count)
                    {
                        request.DeferredError = RedisErrors.WrongArgumentCount(spec.Name);
                        break;
                    }
                    string value = args.Text(i + 1);
                    if (arg.Equals("INDENT", StringComparison.OrdinalIgnoreCase)) request.Indent = value;
                    else if (arg.Equals("NEWLINE", StringComparison.OrdinalIgnoreCase)) request.Newline = value;
                    else request.Space = value;
                    i += 2;
                }
                else if (arg.Equals("NOESCAPE", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                }
                else
                {
                    request.Paths.Add(arg);
                    i++;
                }
            }
            if (request.DeferredError != null && !request.FormatBeforePath) throw new CommandException(request.DeferredError);
            return Command(spec, request, (e, c, r, t) => e.JsonGetAsync(c, r, t));
        }

        private static DataTypeCommand ParseSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonSetRequest request = new JsonSetRequest { Key = args.Key(1), Path = args.Text(2), Value = args.Bytes(3) };
            int i = 4;
            while (i < args.Count)
            {
                string arg = args.Text(i);
                if (arg.Equals("NX", StringComparison.OrdinalIgnoreCase) && request.Condition == JsonSetConditionEnum.None)
                {
                    request.Condition = JsonSetConditionEnum.NotExists;
                    i++;
                }
                else if (arg.Equals("XX", StringComparison.OrdinalIgnoreCase) && request.Condition == JsonSetConditionEnum.None)
                {
                    request.Condition = JsonSetConditionEnum.AlreadyExists;
                    i++;
                }
                else if (arg.Equals("FORMAT", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Count) throw WrongArity(spec);
                    InputFormat(args.Text(i + 1));
                    i += 2;
                }
                else if (arg.Equals("FPHA", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Count) throw WrongArity(spec);
                    switch (args.Text(i + 1).ToUpperInvariant())
                    {
                        case "BF16": request.FloatType = JsonFloatTypeEnum.BF16; break;
                        case "FP16": request.FloatType = JsonFloatTypeEnum.FP16; break;
                        case "FP32": request.FloatType = JsonFloatTypeEnum.FP32; break;
                        case "FP64": request.FloatType = JsonFloatTypeEnum.FP64; break;
                        default: throw new CommandException("ERR invalid FPHA type");
                    }
                    i += 2;
                }
                else
                {
                    throw new CommandException("ERR syntax error");
                }
            }
            return Command(spec, request, (e, c, r, t) => e.JsonSetAsync(c, r, t));
        }

        private static DataTypeCommand ParseMerge(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonMergeRequest request = new JsonMergeRequest { Key = args.Key(1), Path = args.Text(2), Value = args.Bytes(3) };
            int i = 4;
            while (i < args.Count)
            {
                if (!args.Text(i).Equals("FORMAT", StringComparison.OrdinalIgnoreCase)) throw new CommandException("ERR syntax error");
                if (i + 1 >= args.Count) throw WrongArity(spec);
                InputFormat(args.Text(i + 1));
                i += 2;
            }
            return Command(spec, request, (e, c, r, t) => e.JsonMergeAsync(c, r, t));
        }

        private static DataTypeCommand ParseMSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonMSetRequest request = new JsonMSetRequest();
            int i = 1;
            while (i + 2 < args.Count)
            {
                request.Entries.Add(new JsonMSetEntry { Key = args.Key(i), Path = args.Text(i + 1), Value = args.Bytes(i + 2) });
                i += 3;
            }
            if (i < args.Count) request.TailKey = args.Key(i);
            return Command(spec, request, (e, c, r, t) => e.JsonMSetAsync(c, r, t));
        }

        private static DataTypeCommand ParseMGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonMGetRequest request = new JsonMGetRequest { Keys = args.Keys(1, args.Count - 2), Path = args.Text(args.Count - 1) };
            return Command(spec, request, (e, c, r, t) => e.JsonMGetAsync(c, r, t));
        }

        private static DataTypeCommand ParseDel(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonDelAsync(c, r, t));
        }

        private static DataTypeCommand ParseType(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonTypeAsync(c, r, t));
        }

        private static DataTypeCommand ParseNumber(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonNumberOpEnum op = spec.Name == "JSON.NUMINCRBY" ? JsonNumberOpEnum.IncrBy : (spec.Name == "JSON.NUMMULTBY" ? JsonNumberOpEnum.MultBy : JsonNumberOpEnum.PowBy);
            JsonNumberRequest request = new JsonNumberRequest { Key = args.Key(1), Path = args.Text(2), Operand = args.Bytes(3), Operation = op };
            return Command(spec, request, (e, c, r, t) => e.JsonNumberAsync(c, r, t));
        }

        private static DataTypeCommand ParseToggle(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonToggleAsync(c, r, t));
        }

        private static DataTypeCommand ParseStrAppend(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonStrAppendRequest request = new JsonStrAppendRequest { Key = args.Key(1) };
            if (args.Count > 3)
            {
                request.Path = args.Text(2);
                request.Value = args.Bytes(3);
            }
            else
            {
                request.Value = args.Bytes(2);
            }
            return Command(spec, request, (e, c, r, t) => e.JsonStrAppendAsync(c, r, t));
        }

        private static DataTypeCommand ParseStrLen(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonStrLenAsync(c, r, t));
        }

        private static DataTypeCommand ParseArrAppend(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count < 4) throw WrongArity(spec);
            JsonArrAppendRequest request = new JsonArrAppendRequest { Key = args.Key(1), Path = args.Text(2), Values = args.BytesList(3, args.Count - 3) };
            return Command(spec, request, (e, c, r, t) => e.JsonArrAppendAsync(c, r, t));
        }

        private static DataTypeCommand ParseArrIndex(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonArrIndexRequest request = new JsonArrIndexRequest { Key = args.Key(1), Path = args.Text(2), Value = args.Bytes(3) };
            if (args.Count > 4) request.Start = Integer(args, 4);
            if (args.Count > 5) request.Stop = Integer(args, 5);
            if (args.Count > 6) throw WrongArity(spec);
            return Command(spec, request, (e, c, r, t) => e.JsonArrIndexAsync(c, r, t));
        }

        private static DataTypeCommand ParseArrInsert(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonArrInsertRequest request = new JsonArrInsertRequest { Key = args.Key(1), Path = args.Text(2), Index = Integer(args, 3), Values = args.BytesList(4, args.Count - 4) };
            return Command(spec, request, (e, c, r, t) => e.JsonArrInsertAsync(c, r, t));
        }

        private static DataTypeCommand ParseArrLen(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonArrLenAsync(c, r, t));
        }

        private static DataTypeCommand ParseArrPop(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonArrPopRequest request = new JsonArrPopRequest { Key = args.Key(1) };
            int pathIndex = 2;
            if (args.Count > 3 && args.Text(2).Equals("FORMAT", StringComparison.OrdinalIgnoreCase))
            {
                JsonReplyFormatEnum? format = ReplyFormat(args.Text(3));
                if (format == null || format.Value == JsonReplyFormatEnum.String) throw new CommandException("ERR wrong reply format");
                request.Format = format.Value;
                request.FormatGiven = true;
                pathIndex = 4;
            }
            if (args.Count > pathIndex)
            {
                request.Path = args.Text(pathIndex);
                long index;
                request.Index = args.Count > pathIndex + 1 && CommandArguments.TryParseLong(args.Span(pathIndex + 1), out index) ? index : -1;
            }
            return Command(spec, request, (e, c, r, t) => e.JsonArrPopAsync(c, r, t));
        }

        private static DataTypeCommand ParseArrTrim(CommandArguments args, DataTypeCommandSpec spec)
        {
            JsonArrTrimRequest request = new JsonArrTrimRequest { Key = args.Key(1), Path = args.Text(2), Start = Integer(args, 3), Stop = Integer(args, 4) };
            return Command(spec, request, (e, c, r, t) => e.JsonArrTrimAsync(c, r, t));
        }

        private static DataTypeCommand ParseObjKeys(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonObjKeysAsync(c, r, t));
        }

        private static DataTypeCommand ParseObjLen(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonObjLenAsync(c, r, t));
        }

        private static DataTypeCommand ParseClear(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw WrongArity(spec);
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonClearAsync(c, r, t));
        }

        private static DataTypeCommand ParseDebug(CommandArguments args, DataTypeCommandSpec spec)
        {
            string sub = args.Text(1).ToUpperInvariant();
            if (sub == "MEMORY")
            {
                if (args.Count < 3) throw WrongArity(spec);
                JsonPathRequest request = new JsonPathRequest { Key = args.Key(2), Path = args.Count > 3 ? args.Text(3) : null };
                return Command(spec, request, (e, c, r, t) => e.JsonDebugMemoryAsync(c, r, t));
            }
            if (sub == "HELP") return DataTypeCommandParser.Constant(spec, JsonReplies.DebugHelp());
            if (sub == "DEFRAG_INFO") return DataTypeCommandParser.Constant(spec, JsonReplies.DefragInfo());
            throw new CommandException("ERR unknown subcommand - try `JSON.DEBUG HELP`");
        }

        private static DataTypeCommand ParseResp(CommandArguments args, DataTypeCommandSpec spec)
        {
            return Command(spec, KeyPath(args), (e, c, r, t) => e.JsonRespAsync(c, r, t));
        }

        #endregion
    }
}
