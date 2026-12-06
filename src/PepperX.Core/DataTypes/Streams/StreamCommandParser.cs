namespace PepperX.Core.DataTypes.Streams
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
    /// Parses the stream commands (<c>XADD</c>, <c>XLEN</c>, <c>XRANGE</c>, <c>XREVRANGE</c>, <c>XREAD</c>,
    /// <c>XDEL</c>, <c>XDELEX</c>, <c>XTRIM</c>, <c>XSETID</c>, <c>XGROUP</c>, <c>XREADGROUP</c>, <c>XACK</c>,
    /// <c>XACKDEL</c>, <c>XNACK</c>, <c>XPENDING</c>, <c>XCLAIM</c>, <c>XAUTOCLAIM</c>, <c>XINFO</c>) into requests,
    /// with Redis 8.12.1's arity and argument errors. Arity is checked by <see cref="DataTypeCommandParser"/>
    /// before these run. Every argument error is raised here, before the engine looks at the key; Redis checks
    /// the key type, its existence, or the group first for some commands (<c>XGROUP</c>, <c>XINFO</c>,
    /// <c>XACK</c>, <c>XNACK</c>, <c>XCLAIM</c>, the ids of <c>XREAD</c> and <c>XREADGROUP</c>), so a command
    /// with both a bad argument and a missing key or group reports the argument error.
    /// </summary>
    public static class StreamCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries (<c>XGROUP</c> and <c>XINFO</c> are containers with subcommands).
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = BuildSpecs();

        #endregion

        #region Private-Members

        private static string MaxLenNegative => "ERR The MAXLEN argument must be >= 0.";

        private static string LimitNegative => "ERR The LIMIT argument must be >= 0.";

        private static string TrimBothStrategies => "ERR syntax error, MAXLEN and MINID options at the same time are not compatible";

        private static string LimitWithoutStrategy => "ERR syntax error, LIMIT cannot be used without specifying a trimming strategy";

        private static string LimitWithoutApprox => "ERR syntax error, LIMIT cannot be used without the special ~ option";

        private static string AddZeroId => "ERR The ID specified in XADD must be greater than 0-0";

        private static string IdmpNotSupported => "ERR IDMP and IDMPAUTO are not supported";

        private static string InvalidStartId => "ERR invalid start ID for the interval";

        private static string InvalidEndId => "ERR invalid end ID for the interval";

        private static string NumIdsNotPositive => "ERR Number of IDs must be a positive integer";

        private static string NumIdsMismatch => "ERR The `numids` parameter must match the number of arguments";

        private static string EntriesAddedNegative => "ERR entries_added must be positive";

        private static string SetIdBelowMaxDeleted => "ERR The ID specified in XSETID is smaller than the provided max_deleted_entry_id";

        private static string EntriesReadRange => "ERR value for ENTRIESREAD must be positive or -1";

        private static string BlockNotInteger => "ERR timeout is not an integer or out of range";

        private static string BlockOutOfRange => "ERR timeout is out of range";

        private static string GreaterOutsideGroup => "ERR The > ID can be specified only when calling XREADGROUP using the GROUP <group> <consumer> option.";

        private static string DollarInGroup => "ERR The $ ID is meaningless in the context of XREADGROUP: you want to read the history of this consumer by specifying a proper ID, or use the > ID to get new messages. The $ ID would just return an empty result set.";

        private static string PlusInGroup => "ERR The + ID is meaningless in the context of XREADGROUP: you want to read the history of this consumer by specifying a proper ID, or use the > ID to get new messages. The + ID would just return an empty result set.";

        private static string MaxCountNotPositive => "ERR MAXCOUNT must be a positive integer";

        private static string MaxSizeNotPositive => "ERR MAXSIZE must be a positive integer";

        private static string MissingGroup => "ERR Missing GROUP option for XREADGROUP";

        private static string ClaimIdleNotInteger => "ERR min-idle-time is not an integer or out of range";

        private static string ClaimIdleNegative => "ERR min-idle-time must be a positive integer";

        private static string NackMode => "ERR mode must be SILENT, FAIL, or FATAL";

        private static string NackNumIds => "ERR numids must be a positive integer";

        private static string NackNumIdsMismatch => "ERR number of IDs doesn't match numids";

        private static string NackRetryCount => "ERR Invalid RETRYCOUNT value, must be >= 0";

        private static string ClaimMinIdle => "ERR Invalid min-idle-time argument for XCLAIM";

        private static string ClaimIdle => "ERR Invalid IDLE option argument for XCLAIM";

        private static string ClaimTime => "ERR Invalid TIME option argument for XCLAIM";

        private static string ClaimRetryCount => "ERR Invalid RETRYCOUNT option argument for XCLAIM";

        private static string AutoClaimMinIdle => "ERR Invalid min-idle-time argument for XAUTOCLAIM";

        private static string AutoClaimCount => "ERR COUNT must be > 0";

        private static readonly IReadOnlyList<string> _GroupHelp = new List<string>
        {
            "CREATE <key> <groupname> <id|$> [option]",
            "    Create a new consumer group. Options are:",
            "    * MKSTREAM",
            "      Create the empty stream if it does not exist.",
            "    * ENTRIESREAD entries_read",
            "      Set the group's entries_read counter (internal use).",
            "CREATECONSUMER <key> <groupname> <consumer>",
            "    Create a new consumer in the specified group.",
            "DELCONSUMER <key> <groupname> <consumer>",
            "    Remove the specified consumer.",
            "DESTROY <key> <groupname>",
            "    Remove the specified group.",
            "SETID <key> <groupname> <id|$> [ENTRIESREAD entries_read]",
            "    Set the current group ID and entries_read counter."
        };

        private static readonly IReadOnlyList<string> _InfoHelp = new List<string>
        {
            "CONSUMERS <key> <groupname>",
            "    Show consumers of <groupname>.",
            "GROUPS <key>",
            "    Show the stream consumer groups.",
            "STREAM <key> [FULL [COUNT <count>]",
            "    Show information about the stream."
        };

        #endregion

        #region Private-Methods

        private static List<DataTypeCommandSpec> BuildSpecs()
        {
            DataTypeFamilyEnum f = DataTypeFamilyEnum.Stream;
            DataTypeCommandFlagsEnum w = DataTypeCommandFlagsEnum.Write;
            DataTypeCommandFlagsEnum r = DataTypeCommandFlagsEnum.ReadOnly;
            DataTypeCommandFlagsEnum oom = DataTypeCommandFlagsEnum.DenyOom;
            DataTypeCommandFlagsEnum fast = DataTypeCommandFlagsEnum.Fast;
            DataTypeCommandFlagsEnum blocking = DataTypeCommandFlagsEnum.Blocking | DataTypeCommandFlagsEnum.MovableKeys;

            List<DataTypeCommandSpec> group = new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("XGROUP|CREATE", -5, f, w | oom, ParseGroupCreate),
                new DataTypeCommandSpec("XGROUP|SETID", -5, f, w, ParseGroupSetId),
                new DataTypeCommandSpec("XGROUP|DESTROY", 4, f, w, ParseGroupDestroy),
                new DataTypeCommandSpec("XGROUP|CREATECONSUMER", 5, f, w | oom, ParseConsumerCreate),
                new DataTypeCommandSpec("XGROUP|DELCONSUMER", 5, f, w, ParseConsumerDelete),
                new DataTypeCommandSpec("XGROUP|HELP", 2, f, DataTypeCommandFlagsEnum.NoEngine,
                    (CommandArguments a, DataTypeCommandSpec s) => DataTypeCommandParser.Constant(s, DataTypeCommandParser.HelpReply("XGROUP", _GroupHelp)))
            };

            List<DataTypeCommandSpec> info = new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("XINFO|STREAM", -3, f, r, ParseInfoStream),
                new DataTypeCommandSpec("XINFO|GROUPS", 3, f, r, ParseInfoGroups),
                new DataTypeCommandSpec("XINFO|CONSUMERS", 4, f, r, ParseInfoConsumers),
                new DataTypeCommandSpec("XINFO|HELP", 2, f, DataTypeCommandFlagsEnum.NoEngine,
                    (CommandArguments a, DataTypeCommandSpec s) => DataTypeCommandParser.Constant(s, DataTypeCommandParser.HelpReply("XINFO", _InfoHelp)))
            };

            return new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("XADD", -5, f, w | oom | fast, ParseAdd),
                new DataTypeCommandSpec("XLEN", 2, f, r | fast, ParseLength),
                new DataTypeCommandSpec("XRANGE", -4, f, r, ParseRange),
                new DataTypeCommandSpec("XREVRANGE", -4, f, r, ParseRange),
                new DataTypeCommandSpec("XREAD", -4, f, r | blocking, ParseRead),
                new DataTypeCommandSpec("XDEL", -3, f, w | fast, ParseDelete),
                new DataTypeCommandSpec("XDELEX", -5, f, w | fast, ParseDeleteEx),
                new DataTypeCommandSpec("XTRIM", -4, f, w, ParseTrim),
                new DataTypeCommandSpec("XSETID", -3, f, w | oom | fast, ParseSetId),
                new DataTypeCommandSpec("XGROUP", -2, f, DataTypeCommandFlagsEnum.None,
                    (CommandArguments a, DataTypeCommandSpec s) => DataTypeCommandParser.ParseSubcommand(a, s), group),
                new DataTypeCommandSpec("XREADGROUP", -7, f, w | blocking, ParseReadGroup),
                new DataTypeCommandSpec("XACK", -4, f, w | fast, ParseAcknowledge),
                new DataTypeCommandSpec("XACKDEL", -6, f, w | fast, ParseAcknowledgeDelete),
                new DataTypeCommandSpec("XNACK", -7, f, w | fast, ParseNegativeAcknowledge),
                new DataTypeCommandSpec("XPENDING", -3, f, r, ParsePending),
                new DataTypeCommandSpec("XCLAIM", -6, f, w | fast, ParseClaim),
                new DataTypeCommandSpec("XAUTOCLAIM", -6, f, w | fast, ParseAutoClaim),
                new DataTypeCommandSpec("XINFO", -2, f, DataTypeCommandFlagsEnum.None,
                    (CommandArguments a, DataTypeCommandSpec s) => DataTypeCommandParser.ParseSubcommand(a, s), info)
            };
        }

        #region Ids

        private static StreamId StrictId(CommandArguments args, int index)
        {
            StreamId id;
            bool seqGiven;
            if (!StreamId.TryParse(args.Span(index), 0, true, false, out id, out seqGiven)) throw new CommandException(RedisErrors.InvalidStreamId);
            return id;
        }

        private static bool TryStrictId(CommandArguments args, int index, out StreamId id)
        {
            bool seqGiven;
            return StreamId.TryParse(args.Span(index), 0, true, false, out id, out seqGiven);
        }

        private static List<StreamId> StrictIds(CommandArguments args, int start, int count)
        {
            List<StreamId> ids = new List<StreamId>(count);
            for (int i = start; i < start + count; i++) ids.Add(StrictId(args, i));
            return ids;
        }

        /// <summary>
        /// Redis <c>streamParseIntervalIDOrReply</c> followed by the exclusive-bound adjustment.
        /// </summary>
        private static StreamId IntervalId(CommandArguments args, int index, bool isStart)
        {
            ReadOnlySpan<byte> s = args.Span(index);
            bool exclusive = s.Length > 1 && s[0] == (byte)'(';
            StreamId id;
            bool seqGiven;
            ulong missing = isStart ? 0 : UInt64.MaxValue;
            bool ok = exclusive
                ? StreamId.TryParse(s.Slice(1), missing, true, false, out id, out seqGiven)
                : StreamId.TryParse(s, missing, false, false, out id, out seqGiven);
            if (!ok) throw new CommandException(RedisErrors.InvalidStreamId);
            if (!exclusive) return id;
            StreamId adjusted;
            if (isStart)
            {
                if (!id.TryIncrement(out adjusted)) throw new CommandException(InvalidStartId);
            }
            else
            {
                if (!id.TryDecrement(out adjusted)) throw new CommandException(InvalidEndId);
            }
            return adjusted;
        }

        private static bool TryPolicy(CommandArguments args, int index, out StreamReferencePolicyEnum policy)
        {
            policy = StreamReferencePolicyEnum.KeepRef;
            if (args.Is(index, "KEEPREF")) return true;
            if (args.Is(index, "DELREF"))
            {
                policy = StreamReferencePolicyEnum.DelRef;
                return true;
            }
            if (args.Is(index, "ACKED"))
            {
                policy = StreamReferencePolicyEnum.Acked;
                return true;
            }
            return false;
        }

        #endregion

        #region Add-and-Trim

        /// <summary>
        /// The shared <c>XADD</c> and <c>XTRIM</c> option loop (Redis <c>streamParseAddOrTrimArgsOrReply</c>).
        /// For <c>XADD</c> it returns the index of the id argument, or the argument count when none was found.
        /// </summary>
        private static int ParseAddOrTrimOptions(CommandArguments args, bool add, StreamTrimSpec trim, out StreamReferencePolicyEnum policy, out bool noMakeStream, out bool idFound)
        {
            policy = StreamReferencePolicyEnum.KeepRef;
            noMakeStream = false;
            idFound = false;
            bool policyGiven = false;
            bool limitGiven = false;
            int i = 2;
            for (; i < args.Count; i++)
            {
                int more = args.Count - 1 - i;
                StreamReferencePolicyEnum p;
                if (add && args.Span(i).Length == 1 && args.Span(i)[0] == (byte)'*')
                {
                    idFound = true;
                    break;
                }
                else if (args.Is(i, "MAXLEN") && more > 0)
                {
                    if (trim.Strategy != StreamTrimStrategyEnum.None) throw new CommandException(TrimBothStrategies);
                    trim.Approximate = false;
                    if (more >= 2 && args.Is(i + 1, "~"))
                    {
                        trim.Approximate = true;
                        i++;
                    }
                    else if (more >= 2 && args.Is(i + 1, "="))
                    {
                        i++;
                    }
                    long max = args.Long(i + 1);
                    if (max < 0) throw new CommandException(MaxLenNegative);
                    i++;
                    trim.Strategy = StreamTrimStrategyEnum.MaxLength;
                    trim.MaxLength = max;
                }
                else if (args.Is(i, "MINID") && more > 0)
                {
                    if (trim.Strategy != StreamTrimStrategyEnum.None) throw new CommandException(TrimBothStrategies);
                    trim.Approximate = false;
                    if (more >= 2 && args.Is(i + 1, "~"))
                    {
                        trim.Approximate = true;
                        i++;
                    }
                    else if (more >= 2 && args.Is(i + 1, "="))
                    {
                        i++;
                    }
                    trim.MinId = StrictId(args, i + 1);
                    i++;
                    trim.Strategy = StreamTrimStrategyEnum.MinId;
                }
                else if (args.Is(i, "LIMIT") && more > 0)
                {
                    long limit = args.Long(i + 1);
                    if (limit < 0) throw new CommandException(LimitNegative);
                    trim.Limit = limit;
                    limitGiven = true;
                    i++;
                }
                else if (add && args.Is(i, "NOMKSTREAM"))
                {
                    noMakeStream = true;
                }
                else if (!policyGiven && TryPolicy(args, i, out p))
                {
                    policy = p;
                    policyGiven = true;
                }
                else if (add && ((args.Is(i, "IDMPAUTO") && more >= 1) || (args.Is(i, "IDMP") && more >= 2)))
                {
                    throw new CommandException(IdmpNotSupported);
                }
                else if (add)
                {
                    idFound = true;
                    break;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (limitGiven)
            {
                if (trim.Strategy == StreamTrimStrategyEnum.None) throw new CommandException(LimitWithoutStrategy);
                if (!trim.Approximate) throw new CommandException(LimitWithoutApprox);
            }
            return i;
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamTrimSpec trim = new StreamTrimSpec();
            StreamReferencePolicyEnum policy;
            bool noMakeStream;
            bool idFound;
            int idIndex = ParseAddOrTrimOptions(args, true, trim, out policy, out noMakeStream, out idFound);

            StreamIdModeEnum mode = StreamIdModeEnum.Auto;
            StreamId id = StreamId.Min;
            bool seqGiven = true;
            if (idFound && !(args.Span(idIndex).Length == 1 && args.Span(idIndex)[0] == (byte)'*'))
            {
                if (!StreamId.TryParse(args.Span(idIndex), 0, true, true, out id, out seqGiven)) throw new CommandException(RedisErrors.InvalidStreamId);
                mode = seqGiven ? StreamIdModeEnum.Explicit : StreamIdModeEnum.AutoSequence;
            }

            int fieldStart = idIndex + 1;
            int fieldCount = args.Count - fieldStart;
            if (!idFound || fieldCount < 2 || fieldCount % 2 == 1) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            if (mode == StreamIdModeEnum.Explicit && id.Ms == 0 && id.Seq == 0) throw new CommandException(AddZeroId);

            StreamAddRequest request = new StreamAddRequest
            {
                Key = args.Key(1),
                NoMakeStream = noMakeStream,
                Policy = policy,
                Trim = trim.Strategy == StreamTrimStrategyEnum.None ? null : trim,
                IdMode = mode,
                Id = id,
                Fields = args.BytesList(fieldStart, fieldCount)
            };
            return new DataTypeCommand<StreamAddRequest, StreamAddResult>(spec, request,
                (e, c, r, t) => e.StreamAddAsync(c, r, t), StreamReplies.Add);
        }

        private static DataTypeCommand ParseTrim(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamTrimSpec trim = new StreamTrimSpec();
            StreamReferencePolicyEnum policy;
            bool noMakeStream;
            bool idFound;
            ParseAddOrTrimOptions(args, false, trim, out policy, out noMakeStream, out idFound);
            if (trim.Strategy == StreamTrimStrategyEnum.None) throw new CommandException(RedisErrors.Syntax);
            StreamTrimRequest request = new StreamTrimRequest { Key = args.Key(1), Trim = trim, Policy = policy };
            return new DataTypeCommand<StreamTrimRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamTrimAsync(c, r, t), StreamReplies.Count);
        }

        #endregion

        #region Basic

        private static DataTypeCommand ParseLength(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamLengthAsync(c, r, t), StreamReplies.Count);
        }

        private static DataTypeCommand ParseRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool reverse = spec.Name == "XREVRANGE";
            StreamId start = IntervalId(args, reverse ? 3 : 2, true);
            StreamId end = IntervalId(args, reverse ? 2 : 3, false);
            long? count = null;
            for (int j = 4; j < args.Count; j++)
            {
                int more = args.Count - j - 1;
                if (args.Is(j, "COUNT") && more >= 1)
                {
                    long c = args.Long(j + 1);
                    count = c < 0 ? 0 : c;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            StreamRangeRequest request = new StreamRangeRequest { Key = args.Key(1), Start = start, End = end, Count = count, Reverse = reverse };
            return new DataTypeCommand<StreamRangeRequest, StreamEntriesResult>(spec, request,
                (e, c, r, t) => e.StreamRangeAsync(c, r, t), StreamReplies.Range);
        }

        private static DataTypeCommand ParseDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamIdsRequest request = new StreamIdsRequest { Key = args.Key(1), Ids = StrictIds(args, 2, args.Count - 2) };
            return new DataTypeCommand<StreamIdsRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamDeleteAsync(c, r, t), StreamReplies.Count);
        }

        /// <summary>
        /// The <c>[KEEPREF|DELREF|ACKED] IDS numids id ...</c> tail of <c>XDELEX</c> and <c>XACKDEL</c>.
        /// </summary>
        private static List<StreamId> ParsePolicyAndIds(CommandArguments args, int start, out StreamReferencePolicyEnum policy)
        {
            policy = StreamReferencePolicyEnum.KeepRef;
            bool policyGiven = false;
            int idsStart = -1;
            long numIds = 0;
            int i = start;
            while (i < args.Count)
            {
                int more = args.Count - 1 - i;
                StreamReferencePolicyEnum p;
                if (args.Is(i, "IDS") && more > 0)
                {
                    numIds = args.LongInRange(i + 1, 1, Int64.MaxValue, NumIdsNotPositive);
                    i += 2;
                    if (numIds > args.Count - i) throw new CommandException(NumIdsMismatch);
                    idsStart = i;
                    i += (int)numIds;
                }
                else if (!policyGiven && TryPolicy(args, i, out p))
                {
                    policy = p;
                    policyGiven = true;
                    i++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            if (idsStart < 0) throw new CommandException(RedisErrors.Syntax);
            return StrictIds(args, idsStart, (int)numIds);
        }

        private static DataTypeCommand ParseDeleteEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamReferencePolicyEnum policy;
            List<StreamId> ids = ParsePolicyAndIds(args, 2, out policy);
            StreamDeleteExRequest request = new StreamDeleteExRequest { Key = args.Key(1), Policy = policy, Ids = ids };
            return new DataTypeCommand<StreamDeleteExRequest, StreamCodesResult>(spec, request,
                (e, c, r, t) => e.StreamDeleteExAsync(c, r, t), StreamReplies.Codes);
        }

        private static DataTypeCommand ParseSetId(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamId id = StrictId(args, 2);
            long? entriesAdded = null;
            StreamId? maxDeleted = null;
            int i = 3;
            while (i < args.Count)
            {
                int more = args.Count - 1 - i;
                if (args.Is(i, "ENTRIESADDED") && more > 0)
                {
                    long v = args.Long(i + 1);
                    if (v < 0) throw new CommandException(EntriesAddedNegative);
                    entriesAdded = v;
                    i += 2;
                }
                else if (args.Is(i, "MAXDELETEDID") && more > 0)
                {
                    StreamId m = StrictId(args, i + 1);
                    if (id < m) throw new CommandException(SetIdBelowMaxDeleted);
                    maxDeleted = m;
                    i += 2;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            StreamSetIdRequest request = new StreamSetIdRequest { Key = args.Key(1), LastId = id, EntriesAdded = entriesAdded, MaxDeletedId = maxDeleted };
            return new DataTypeCommand<StreamSetIdRequest, OkResult>(spec, request,
                (e, c, r, t) => e.StreamSetIdAsync(c, r, t), StreamReplies.Ok);
        }

        #endregion

        #region Read

        /// <summary>
        /// The options shared by <c>XREAD</c> and <c>XREADGROUP</c> (Redis <c>xreadCommand</c>).
        /// </summary>
        private sealed class ReadOptions
        {
            public long? Count { get; set; }

            public long? MaxCount { get; set; }

            public long? MaxSize { get; set; }

            public double? BlockSeconds { get; set; }

            public byte[]? Group { get; set; }

            public byte[]? Consumer { get; set; }

            public bool NoAck { get; set; }

            public long? ClaimMinIdleMs { get; set; }

            public List<StreamReadPosition> Positions { get; } = new List<StreamReadPosition>();
        }

        private static string OnlyInReadGroup(string option)
        {
            return "ERR The " + option + " option is only supported by XREADGROUP. You called XREAD instead.";
        }

        private static ReadOptions ParseReadOptions(CommandArguments args, bool group)
        {
            ReadOptions o = new ReadOptions();
            int streamsArg = 0;
            int streamsCount = 0;
            for (int i = 1; i < args.Count; i++)
            {
                int more = args.Count - i - 1;
                if (args.Is(i, "BLOCK") && more > 0)
                {
                    i++;
                    long ms = args.Long(i, BlockNotInteger);
                    if (ms < 0) throw new CommandException(RedisErrors.TimeoutNegative);
                    if (ms > 0 && ms > Int64.MaxValue - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) throw new CommandException(BlockOutOfRange);
                    o.BlockSeconds = ms / 1000.0;
                }
                else if (args.Is(i, "COUNT") && more > 0)
                {
                    i++;
                    long c = args.Long(i);
                    o.Count = c <= 0 ? (long?)null : c;
                }
                else if (args.Is(i, "MAXCOUNT") && more > 0)
                {
                    i++;
                    long c = args.Long(i);
                    if (c <= 0) throw new CommandException(MaxCountNotPositive);
                    o.MaxCount = c;
                }
                else if (args.Is(i, "MAXSIZE") && more > 0)
                {
                    i++;
                    long c = args.Long(i);
                    if (c <= 0) throw new CommandException(MaxSizeNotPositive);
                    o.MaxSize = c;
                }
                else if (args.Is(i, "STREAMS") && more > 0)
                {
                    streamsArg = i + 1;
                    streamsCount = args.Count - streamsArg;
                    if (streamsCount % 2 != 0)
                    {
                        if (group) throw new CommandException("ERR Unbalanced 'xreadgroup' list of streams: for each stream key an ID or '>' must be specified.");
                        throw new CommandException("ERR Unbalanced 'xread' list of streams: for each stream key an ID, '+', or '$' must be specified.");
                    }
                    streamsCount /= 2;
                    break;
                }
                else if (args.Is(i, "GROUP") && more >= 2)
                {
                    if (!group) throw new CommandException(OnlyInReadGroup("GROUP"));
                    o.Group = args.Bytes(i + 1);
                    o.Consumer = args.Bytes(i + 2);
                    i += 2;
                }
                else if (args.Is(i, "NOACK"))
                {
                    if (!group) throw new CommandException(OnlyInReadGroup("NOACK"));
                    o.NoAck = true;
                }
                else if (args.Is(i, "CLAIM") && more > 0)
                {
                    if (!group) throw new CommandException(OnlyInReadGroup("CLAIM"));
                    i++;
                    long idle = args.Long(i, ClaimIdleNotInteger);
                    if (idle < 0) throw new CommandException(ClaimIdleNegative);
                    o.ClaimMinIdleMs = idle;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (streamsArg == 0) throw new CommandException(RedisErrors.Syntax);
            if (group && o.Group == null) throw new CommandException(MissingGroup);

            for (int k = 0; k < streamsCount; k++)
            {
                int idIndex = streamsArg + streamsCount + k;
                ReadOnlySpan<byte> s = args.Span(idIndex);
                StreamReadPosition position = new StreamReadPosition { Key = args.Key(streamsArg + k) };
                bool single = s.Length == 1;
                if (single && s[0] == (byte)'$')
                {
                    if (group) throw new CommandException(DollarInGroup);
                    position.Kind = StreamReadStartKindEnum.NewEntries;
                }
                else if (single && s[0] == (byte)'>')
                {
                    if (!group) throw new CommandException(GreaterOutsideGroup);
                    position.Kind = StreamReadStartKindEnum.Undelivered;
                }
                else if (single && s[0] == (byte)'+')
                {
                    if (group) throw new CommandException(PlusInGroup);
                    position.Kind = StreamReadStartKindEnum.LastEntry;
                }
                else
                {
                    position.Kind = StreamReadStartKindEnum.Id;
                    position.Id = StrictId(args, idIndex);
                }
                o.Positions.Add(position);
            }
            return o;
        }

        private static DataTypeCommand ParseRead(CommandArguments args, DataTypeCommandSpec spec)
        {
            ReadOptions o = ParseReadOptions(args, false);
            StreamReadRequest request = new StreamReadRequest { Count = o.Count, MaxCount = o.MaxCount, MaxSize = o.MaxSize };
            request.Positions.AddRange(o.Positions);
            DataTypeCommand<StreamReadRequest, StreamReadResult>? command = null;
            command = new DataTypeCommand<StreamReadRequest, StreamReadResult>(spec, request,
                (IDataTypeEngine e, DataTypeContext c, StreamReadRequest r, CancellationToken t) => ReadAndResolveAsync(command!, e, c, r, t),
                StreamReplies.Read);
            command.BlockTimeoutSeconds = o.BlockSeconds;
            return command;
        }

        /// <summary>
        /// The <c>XREAD</c> try: after it, a blocking read resolves <c>$</c> and <c>+</c> in place to the ids the
        /// engine started after, so retries from the blocking registry wait for entries newer than those, as Redis
        /// does.
        /// </summary>
        private static async Task<StreamReadResult> ReadAndResolveAsync(DataTypeCommand command, IDataTypeEngine engine, DataTypeContext context, StreamReadRequest request, CancellationToken token)
        {
            StreamReadResult result = await engine.StreamReadAsync(context, request, token).ConfigureAwait(false);
            if (command.BlockTimeoutSeconds.HasValue && result != null)
            {
                for (int i = 0; i < request.Positions.Count && i < result.ResolvedIds.Count; i++)
                {
                    StreamReadPosition p = request.Positions[i];
                    if (p.Kind == StreamReadStartKindEnum.NewEntries || p.Kind == StreamReadStartKindEnum.LastEntry)
                    {
                        p.Kind = StreamReadStartKindEnum.Id;
                        p.Id = result.ResolvedIds[i];
                    }
                }
            }
            return result!;
        }

        private static DataTypeCommand ParseReadGroup(CommandArguments args, DataTypeCommandSpec spec)
        {
            ReadOptions o = ParseReadOptions(args, true);
            StreamReadGroupRequest request = new StreamReadGroupRequest
            {
                Group = o.Group!,
                Consumer = o.Consumer!,
                Count = o.Count,
                MaxCount = o.MaxCount,
                MaxSize = o.MaxSize,
                ClaimMinIdleMs = o.ClaimMinIdleMs,
                NoAck = o.NoAck
            };
            request.Positions.AddRange(o.Positions);
            DataTypeCommand<StreamReadGroupRequest, StreamReadResult> command = new DataTypeCommand<StreamReadGroupRequest, StreamReadResult>(spec, request,
                (e, c, r, t) => e.StreamReadGroupAsync(c, r, t), StreamReplies.ReadGroup);
            command.BlockTimeoutSeconds = o.BlockSeconds;
            return command;
        }

        #endregion

        #region Groups

        private static string SubcommandSyntax(CommandArguments args, string parent)
        {
            return "ERR unknown subcommand or wrong number of arguments for '" + args.Text(1) + "'. Try " + parent + " HELP.";
        }

        /// <summary>
        /// The <c>XGROUP CREATE</c> and <c>SETID</c> options, the argument-count check, and the start id.
        /// </summary>
        private static void ParseGroupStart(CommandArguments args, bool create, out bool makeStream, out long? entriesRead, out StreamReadStartKindEnum kind, out StreamId id)
        {
            makeStream = false;
            entriesRead = null;
            int i = 5;
            while (i < args.Count)
            {
                if (create && args.Is(i, "MKSTREAM"))
                {
                    makeStream = true;
                    i++;
                }
                else if (args.Is(i, "ENTRIESREAD") && i + 1 < args.Count)
                {
                    long v = args.Long(i + 1);
                    if (v < 0 && v != -1) throw new CommandException(EntriesReadRange);
                    entriesRead = v;
                    i += 2;
                }
                else
                {
                    throw new CommandException(SubcommandSyntax(args, "XGROUP"));
                }
            }
            bool countOk = create ? args.Count >= 5 && args.Count <= 8 : args.Count == 5 || args.Count == 7;
            if (!countOk) throw new CommandException(SubcommandSyntax(args, "XGROUP"));
            ReadOnlySpan<byte> s = args.Span(4);
            if (s.Length == 1 && s[0] == (byte)'$')
            {
                kind = StreamReadStartKindEnum.NewEntries;
                id = StreamId.Min;
            }
            else
            {
                kind = StreamReadStartKindEnum.Id;
                id = StrictId(args, 4);
            }
        }

        private static DataTypeCommand ParseGroupCreate(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool makeStream;
            long? entriesRead;
            StreamReadStartKindEnum kind;
            StreamId id;
            ParseGroupStart(args, true, out makeStream, out entriesRead, out kind, out id);
            StreamGroupCreateRequest request = new StreamGroupCreateRequest
            {
                Key = args.Key(2),
                Group = args.Bytes(3),
                StartKind = kind,
                StartId = id,
                MakeStream = makeStream,
                EntriesRead = entriesRead
            };
            return new DataTypeCommand<StreamGroupCreateRequest, OkResult>(spec, request,
                (e, c, r, t) => e.StreamGroupCreateAsync(c, r, t), StreamReplies.Ok);
        }

        private static DataTypeCommand ParseGroupSetId(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool makeStream;
            long? entriesRead;
            StreamReadStartKindEnum kind;
            StreamId id;
            ParseGroupStart(args, false, out makeStream, out entriesRead, out kind, out id);
            StreamGroupSetIdRequest request = new StreamGroupSetIdRequest
            {
                Key = args.Key(2),
                Group = args.Bytes(3),
                StartKind = kind,
                StartId = id,
                EntriesRead = entriesRead
            };
            return new DataTypeCommand<StreamGroupSetIdRequest, OkResult>(spec, request,
                (e, c, r, t) => e.StreamGroupSetIdAsync(c, r, t), StreamReplies.Ok);
        }

        private static DataTypeCommand ParseGroupDestroy(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamGroupRequest request = new StreamGroupRequest { Key = args.Key(2), Group = args.Bytes(3) };
            return new DataTypeCommand<StreamGroupRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamGroupDestroyAsync(c, r, t), StreamReplies.Count);
        }

        private static DataTypeCommand ParseConsumerCreate(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamConsumerRequest request = new StreamConsumerRequest { Key = args.Key(2), Group = args.Bytes(3), Consumer = args.Bytes(4) };
            return new DataTypeCommand<StreamConsumerRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamConsumerCreateAsync(c, r, t), StreamReplies.Count);
        }

        private static DataTypeCommand ParseConsumerDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamConsumerRequest request = new StreamConsumerRequest { Key = args.Key(2), Group = args.Bytes(3), Consumer = args.Bytes(4) };
            return new DataTypeCommand<StreamConsumerRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamConsumerDeleteAsync(c, r, t), StreamReplies.Count);
        }

        #endregion

        #region Acknowledge

        private static DataTypeCommand ParseAcknowledge(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamAcknowledgeRequest request = new StreamAcknowledgeRequest { Key = args.Key(1), Group = args.Bytes(2), Ids = StrictIds(args, 3, args.Count - 3) };
            return new DataTypeCommand<StreamAcknowledgeRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamAcknowledgeAsync(c, r, t), StreamReplies.Count);
        }

        private static DataTypeCommand ParseAcknowledgeDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamReferencePolicyEnum policy;
            List<StreamId> ids = ParsePolicyAndIds(args, 3, out policy);
            StreamAcknowledgeDeleteRequest request = new StreamAcknowledgeDeleteRequest { Key = args.Key(1), Group = args.Bytes(2), Policy = policy, Ids = ids };
            return new DataTypeCommand<StreamAcknowledgeDeleteRequest, StreamCodesResult>(spec, request,
                (e, c, r, t) => e.StreamAcknowledgeDeleteAsync(c, r, t), StreamReplies.Codes);
        }

        private static DataTypeCommand ParseNegativeAcknowledge(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamNackModeEnum mode;
            if (args.Is(3, "SILENT")) mode = StreamNackModeEnum.Silent;
            else if (args.Is(3, "FAIL")) mode = StreamNackModeEnum.Fail;
            else if (args.Is(3, "FATAL")) mode = StreamNackModeEnum.Fatal;
            else throw new CommandException(NackMode);
            if (!args.Is(4, "IDS")) throw new CommandException(UnrecognizedNackOption(args, 4));
            long numIds = args.LongInRange(5, 1, Int32.MaxValue, NackNumIds);
            if (numIds > args.Count - 6) throw new CommandException(NackNumIdsMismatch);
            List<StreamId> ids = StrictIds(args, 6, (int)numIds);
            long? retryCount = null;
            bool force = false;
            for (int i = 6 + (int)numIds; i < args.Count; i++)
            {
                int more = args.Count - 1 - i;
                if (args.Is(i, "RETRYCOUNT") && more > 0)
                {
                    long v = args.Long(i + 1);
                    if (v < 0) throw new CommandException(NackRetryCount);
                    retryCount = v;
                    i++;
                }
                else if (args.Is(i, "FORCE"))
                {
                    force = true;
                }
                else
                {
                    throw new CommandException(UnrecognizedNackOption(args, i));
                }
            }
            StreamNegativeAcknowledgeRequest request = new StreamNegativeAcknowledgeRequest
            {
                Key = args.Key(1),
                Group = args.Bytes(2),
                Mode = mode,
                Ids = ids,
                RetryCount = retryCount,
                Force = force
            };
            return new DataTypeCommand<StreamNegativeAcknowledgeRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StreamNegativeAcknowledgeAsync(c, r, t), StreamReplies.Count);
        }

        private static string UnrecognizedNackOption(CommandArguments args, int index)
        {
            return "ERR Unrecognized XNACK option '" + args.Text(index) + "'";
        }

        #endregion

        #region Pending-and-Claim

        private static DataTypeCommand ParsePending(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count == 3)
            {
                StreamGroupRequest summary = new StreamGroupRequest { Key = args.Key(1), Group = args.Bytes(2) };
                return new DataTypeCommand<StreamGroupRequest, StreamPendingSummaryResult>(spec, summary,
                    (e, c, r, t) => e.StreamPendingSummaryAsync(c, r, t), StreamReplies.PendingSummary);
            }
            if (args.Count < 6 || args.Count > 9) throw new CommandException(RedisErrors.Syntax);
            int startIndex = 3;
            long? minIdle = null;
            if (args.Is(3, "IDLE"))
            {
                minIdle = args.Long(4);
                if (args.Count < 8) throw new CommandException(RedisErrors.Syntax);
                startIndex += 2;
            }
            long count = args.Long(startIndex + 2);
            if (count < 0) count = 0;
            StreamId start = IntervalId(args, startIndex, true);
            StreamId end = IntervalId(args, startIndex + 1, false);
            byte[]? consumer = startIndex + 3 < args.Count ? args.Bytes(startIndex + 3) : null;
            StreamPendingRangeRequest request = new StreamPendingRangeRequest
            {
                Key = args.Key(1),
                Group = args.Bytes(2),
                MinIdleMs = minIdle,
                Start = start,
                End = end,
                Count = count,
                Consumer = consumer
            };
            return new DataTypeCommand<StreamPendingRangeRequest, StreamPendingRangeResult>(spec, request,
                (e, c, r, t) => e.StreamPendingRangeAsync(c, r, t), StreamReplies.PendingRange);
        }

        private static DataTypeCommand ParseClaim(CommandArguments args, DataTypeCommandSpec spec)
        {
            long minIdle = args.Long(4, ClaimMinIdle);
            if (minIdle < 0) minIdle = 0;
            List<StreamId> ids = new List<StreamId>();
            int j = 5;
            for (; j < args.Count; j++)
            {
                StreamId id;
                if (!TryStrictId(args, j, out id)) break;
                ids.Add(id);
            }
            StreamClaimRequest request = new StreamClaimRequest { Key = args.Key(1), Group = args.Bytes(2), Consumer = args.Bytes(3), MinIdleMs = minIdle, Ids = ids };
            for (; j < args.Count; j++)
            {
                int more = args.Count - 1 - j;
                if (args.Is(j, "FORCE"))
                {
                    request.Force = true;
                }
                else if (args.Is(j, "JUSTID"))
                {
                    request.JustId = true;
                }
                else if (args.Is(j, "IDLE") && more > 0)
                {
                    j++;
                    request.IdleMs = args.Long(j, ClaimIdle);
                    request.TimeUnixMs = null;
                }
                else if (args.Is(j, "TIME") && more > 0)
                {
                    j++;
                    request.TimeUnixMs = args.Long(j, ClaimTime);
                    request.IdleMs = null;
                }
                else if (args.Is(j, "RETRYCOUNT") && more > 0)
                {
                    j++;
                    request.RetryCount = args.Long(j, ClaimRetryCount);
                }
                else if (args.Is(j, "LASTID") && more > 0)
                {
                    j++;
                    request.LastId = StrictId(args, j);
                }
                else
                {
                    throw new CommandException("ERR Unrecognized XCLAIM option '" + args.Text(j) + "'");
                }
            }
            return new DataTypeCommand<StreamClaimRequest, StreamClaimResult>(spec, request,
                (e, c, r, t) => e.StreamClaimAsync(c, r, t), StreamReplies.Claim);
        }

        private static DataTypeCommand ParseAutoClaim(CommandArguments args, DataTypeCommandSpec spec)
        {
            long minIdle = args.Long(4, AutoClaimMinIdle);
            if (minIdle < 0) minIdle = 0;
            StreamId start = IntervalId(args, 5, true);
            StreamAutoClaimRequest request = new StreamAutoClaimRequest { Key = args.Key(1), Group = args.Bytes(2), Consumer = args.Bytes(3), MinIdleMs = minIdle, Start = start };
            for (int j = 6; j < args.Count; j++)
            {
                int more = args.Count - 1 - j;
                if (args.Is(j, "COUNT") && more > 0)
                {
                    request.Count = args.LongInRange(j + 1, 1, Int64.MaxValue / 10, AutoClaimCount);
                    j++;
                }
                else if (args.Is(j, "JUSTID"))
                {
                    request.JustId = true;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<StreamAutoClaimRequest, StreamAutoClaimResult>(spec, request,
                (e, c, r, t) => e.StreamAutoClaimAsync(c, r, t), StreamReplies.AutoClaim);
        }

        #endregion

        #region Info

        private static DataTypeCommand ParseInfoStream(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamInfoRequest request = new StreamInfoRequest { Key = args.Key(2) };
            if (args.Count > 3)
            {
                if (!args.Is(3, "FULL")) throw new CommandException(SubcommandSyntax(args, "XINFO"));
                request.Full = true;
                if (args.Count > 4)
                {
                    if (args.Count != 6 || !args.Is(4, "COUNT")) throw new CommandException(SubcommandSyntax(args, "XINFO"));
                    long count = args.Long(5);
                    request.Count = count < 0 ? 10 : count;
                }
            }
            return new DataTypeCommand<StreamInfoRequest, StreamInfoResult>(spec, request,
                (e, c, r, t) => e.StreamInfoAsync(c, r, t), StreamReplies.Info);
        }

        private static DataTypeCommand ParseInfoGroups(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(2) };
            return new DataTypeCommand<KeyRequest, StreamGroupInfoResult>(spec, request,
                (e, c, r, t) => e.StreamGroupInfoAsync(c, r, t), StreamReplies.GroupInfo);
        }

        private static DataTypeCommand ParseInfoConsumers(CommandArguments args, DataTypeCommandSpec spec)
        {
            StreamGroupRequest request = new StreamGroupRequest { Key = args.Key(2), Group = args.Bytes(3) };
            return new DataTypeCommand<StreamGroupRequest, StreamConsumerInfoResult>(spec, request,
                (e, c, r, t) => e.StreamConsumerInfoAsync(c, r, t), StreamReplies.ConsumerInfo);
        }

        #endregion

        #endregion
    }
}
