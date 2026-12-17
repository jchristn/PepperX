namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the list commands into requests, with Redis's argument errors. The blocking forms parse to the same
    /// requests as their non-blocking tries with <see cref="DataTypeCommand.BlockTimeoutSeconds"/> set. Argument
    /// errors that Redis raises only after looking the key up are the engine's.
    /// </summary>
    public static class ListCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("LPUSH", -3, DataTypeFamilyEnum.List, _WriteOomFast, ParsePush),
            new DataTypeCommandSpec("RPUSH", -3, DataTypeFamilyEnum.List, _WriteOomFast, ParsePush),
            new DataTypeCommandSpec("LPUSHX", -3, DataTypeFamilyEnum.List, _WriteOomFast, ParsePush),
            new DataTypeCommandSpec("RPUSHX", -3, DataTypeFamilyEnum.List, _WriteOomFast, ParsePush),
            new DataTypeCommandSpec("LPOP", -2, DataTypeFamilyEnum.List, _WriteFast, ParsePop),
            new DataTypeCommandSpec("RPOP", -2, DataTypeFamilyEnum.List, _WriteFast, ParsePop),
            new DataTypeCommandSpec("LLEN", 2, DataTypeFamilyEnum.List, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseLength),
            new DataTypeCommandSpec("LRANGE", 4, DataTypeFamilyEnum.List, DataTypeCommandFlagsEnum.ReadOnly, ParseRange),
            new DataTypeCommandSpec("LINDEX", 3, DataTypeFamilyEnum.List, DataTypeCommandFlagsEnum.ReadOnly, ParseIndex),
            new DataTypeCommandSpec("LSET", 4, DataTypeFamilyEnum.List, _WriteOom, ParseSet),
            new DataTypeCommandSpec("LINSERT", 5, DataTypeFamilyEnum.List, _WriteOom, ParseInsert),
            new DataTypeCommandSpec("LREM", 4, DataTypeFamilyEnum.List, DataTypeCommandFlagsEnum.Write, ParseRemove),
            new DataTypeCommandSpec("LTRIM", 4, DataTypeFamilyEnum.List, DataTypeCommandFlagsEnum.Write, ParseTrim),
            new DataTypeCommandSpec("LPOS", -3, DataTypeFamilyEnum.List, DataTypeCommandFlagsEnum.ReadOnly, ParsePosition),
            new DataTypeCommandSpec("LMOVE", 5, DataTypeFamilyEnum.List, _WriteOom, ParseMove),
            new DataTypeCommandSpec("RPOPLPUSH", 3, DataTypeFamilyEnum.List, _WriteOom, ParseRightPopLeftPush),
            new DataTypeCommandSpec("LMPOP", -4, DataTypeFamilyEnum.List, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.MovableKeys, ParseMultiPop),
            new DataTypeCommandSpec("LMOVEM", -5, DataTypeFamilyEnum.List, _WriteOom, ParseMoveMany),
            new DataTypeCommandSpec("BLPOP", -3, DataTypeFamilyEnum.List, _WriteBlocking, ParseBlockingPop),
            new DataTypeCommandSpec("BRPOP", -3, DataTypeFamilyEnum.List, _WriteBlocking, ParseBlockingPop),
            new DataTypeCommandSpec("BLMOVE", 6, DataTypeFamilyEnum.List, _WriteOom | DataTypeCommandFlagsEnum.Blocking, ParseMove),
            new DataTypeCommandSpec("BRPOPLPUSH", 4, DataTypeFamilyEnum.List, _WriteOom | DataTypeCommandFlagsEnum.Blocking, ParseRightPopLeftPush),
            new DataTypeCommandSpec("BLMPOP", -5, DataTypeFamilyEnum.List, _WriteBlocking | DataTypeCommandFlagsEnum.MovableKeys, ParseMultiPop),
            new DataTypeCommandSpec("BLMOVEM", -6, DataTypeFamilyEnum.List, _WriteOom | DataTypeCommandFlagsEnum.Blocking, ParseMoveMany)
        };

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum _WriteOomFast = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast;
        private const DataTypeCommandFlagsEnum _WriteFast = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast;
        private const DataTypeCommandFlagsEnum _WriteOom = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private const DataTypeCommandFlagsEnum _WriteBlocking = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Blocking;

        private static string RankZero => "ERR RANK can't be zero: use 1 to start from the first match, 2 from the second ... or use negative to start from the end of the list";
        private static string RankRange => "ERR value is out of range, value must between -9223372036854775807 and 9223372036854775807";
        private static string CountNegative => "ERR COUNT can't be negative";
        private static string MaxLengthNegative => "ERR MAXLEN can't be negative";
        private static string CountNotPositive => "ERR count should be greater than 0";

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParsePush(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListPushRequest request = new ListPushRequest
            {
                Key = args.Key(1),
                End = spec.Name[0] == 'L' ? ListEndEnum.Left : ListEndEnum.Right,
                Elements = args.BytesList(2, args.Count - 2),
                OnlyIfExists = spec.Name.EndsWith("X", StringComparison.Ordinal)
            };
            return new DataTypeCommand<ListPushRequest, CountResult>(spec, request,
                (e, c, r, t) => e.ListPushAsync(c, r, t), ListReplies.Push);
        }

        private static DataTypeCommand ParsePop(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            ListPopRequest request = new ListPopRequest { Key = args.Key(1), End = spec.Name[0] == 'L' ? ListEndEnum.Left : ListEndEnum.Right };
            if (args.Count == 3) request.Count = args.LongInRange(2, 0, Int64.MaxValue, RedisErrors.OutOfRangePositive);
            return new DataTypeCommand<ListPopRequest, ListElementsResult>(spec, request,
                (e, c, r, t) => e.ListPopAsync(c, r, t), ListReplies.Pop);
        }

        private static DataTypeCommand ParseLength(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => e.ListLengthAsync(c, r, t), ListReplies.Length);
        }

        private static DataTypeCommand ParseRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListRangeRequest request = new ListRangeRequest { Key = args.Key(1), Start = args.Long(2), Stop = args.Long(3) };
            return new DataTypeCommand<ListRangeRequest, ListElementsResult>(spec, request,
                (e, c, r, t) => e.ListRangeAsync(c, r, t), ListReplies.Range);
        }

        // Redis looks at the key before the index.
        private static long Index(CommandArguments args, out string? error)
        {
            error = CommandArguments.TryParseLong(args.Span(2), out long index) ? null : RedisErrors.NotInteger;
            return index;
        }

        private static DataTypeCommand ParseIndex(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListIndexRequest request = new ListIndexRequest { Key = args.Key(1), Index = Index(args, out string? error), IndexError = error };
            return new DataTypeCommand<ListIndexRequest, ListElementResult>(spec, request,
                (e, c, r, t) => e.ListIndexAsync(c, r, t), ListReplies.Index);
        }

        private static DataTypeCommand ParseSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListSetRequest request = new ListSetRequest { Key = args.Key(1), Index = Index(args, out string? error), IndexError = error, Element = args.Bytes(3) };
            return new DataTypeCommand<ListSetRequest, OkResult>(spec, request,
                (e, c, r, t) => e.ListSetAsync(c, r, t), ListReplies.Set);
        }

        private static DataTypeCommand ParseInsert(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool before;
            if (args.Is(2, "BEFORE")) before = true;
            else if (args.Is(2, "AFTER")) before = false;
            else throw new CommandException(RedisErrors.Syntax);
            ListInsertRequest request = new ListInsertRequest { Key = args.Key(1), Before = before, Pivot = args.Bytes(3), Element = args.Bytes(4) };
            return new DataTypeCommand<ListInsertRequest, CountResult>(spec, request,
                (e, c, r, t) => e.ListInsertAsync(c, r, t), ListReplies.Insert);
        }

        private static DataTypeCommand ParseRemove(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListRemoveRequest request = new ListRemoveRequest { Key = args.Key(1), Count = args.Long(2), Element = args.Bytes(3) };
            return new DataTypeCommand<ListRemoveRequest, CountResult>(spec, request,
                (e, c, r, t) => e.ListRemoveAsync(c, r, t), ListReplies.Remove);
        }

        private static DataTypeCommand ParseTrim(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListTrimRequest request = new ListTrimRequest { Key = args.Key(1), Start = args.Long(2), Stop = args.Long(3) };
            return new DataTypeCommand<ListTrimRequest, OkResult>(spec, request,
                (e, c, r, t) => e.ListTrimAsync(c, r, t), ListReplies.Trim);
        }

        private static DataTypeCommand ParsePosition(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListPositionRequest request = new ListPositionRequest { Key = args.Key(1), Element = args.Bytes(2) };
            for (int i = 3; i < args.Count; i++)
            {
                bool more = i < args.Count - 1;
                if (more && args.Is(i, "RANK"))
                {
                    i++;
                    long rank = args.Long(i);
                    if (rank < -Int64.MaxValue) throw new CommandException(RankRange);
                    if (rank == 0) throw new CommandException(RankZero);
                    request.Rank = rank;
                }
                else if (more && args.Is(i, "COUNT"))
                {
                    i++;
                    request.Count = args.LongInRange(i, 0, Int64.MaxValue, CountNegative);
                }
                else if (more && args.Is(i, "MAXLEN"))
                {
                    i++;
                    request.MaxLength = args.LongInRange(i, 0, Int64.MaxValue, MaxLengthNegative);
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<ListPositionRequest, ListPositionResult>(spec, request,
                (e, c, r, t) => e.ListPositionAsync(c, r, t), ListReplies.Position);
        }

        private static DataTypeCommand ParseMove(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListMoveRequest request = new ListMoveRequest { Source = args.Key(1), Destination = args.Key(2), From = End(args, 3), To = End(args, 4) };
            double? timeout = null;
            if (spec.Name == "BLMOVE") timeout = Timeout(args, 5);
            DataTypeCommand cmd = new DataTypeCommand<ListMoveRequest, ListElementResult>(spec, request,
                (e, c, r, t) => e.ListMoveAsync(c, r, t), ListReplies.Move);
            cmd.BlockTimeoutSeconds = timeout;
            return cmd;
        }

        private static DataTypeCommand ParseRightPopLeftPush(CommandArguments args, DataTypeCommandSpec spec)
        {
            ListMoveRequest request = new ListMoveRequest { Source = args.Key(1), Destination = args.Key(2), From = ListEndEnum.Right, To = ListEndEnum.Left };
            double? timeout = null;
            if (spec.Name == "BRPOPLPUSH") timeout = Timeout(args, 3);
            DataTypeCommand cmd = new DataTypeCommand<ListMoveRequest, ListElementResult>(spec, request,
                (e, c, r, t) => e.ListMoveAsync(c, r, t), ListReplies.Move);
            cmd.BlockTimeoutSeconds = timeout;
            return cmd;
        }

        private static DataTypeCommand ParseMultiPop(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool blocking = spec.Name == "BLMPOP";
            int numKeysIndex = blocking ? 2 : 1;
            long numKeys = args.LongInRange(numKeysIndex, 1, Int64.MaxValue, RedisErrors.NumKeysNotPositive);
            if (numKeys > args.Count - numKeysIndex - 2) throw new CommandException(RedisErrors.Syntax);
            int whereIndex = numKeysIndex + (int)numKeys + 1;
            ListMultiPopRequest request = new ListMultiPopRequest { Keys = args.Keys(numKeysIndex + 1, (int)numKeys), End = End(args, whereIndex) };
            bool sawCount = false;
            for (int i = whereIndex + 1; i < args.Count; i++)
            {
                if (!sawCount && args.Is(i, "COUNT") && i < args.Count - 1)
                {
                    i++;
                    request.Count = args.LongInRange(i, 1, Int64.MaxValue, CountNotPositive);
                    sawCount = true;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            double? timeout = null;
            if (blocking) timeout = Timeout(args, 1);
            DataTypeCommand cmd = new DataTypeCommand<ListMultiPopRequest, ListMultiPopResult>(spec, request,
                (e, c, r, t) => e.ListMultiPopAsync(c, r, t), ListReplies.MultiPop);
            cmd.BlockTimeoutSeconds = timeout;
            return cmd;
        }

        private static DataTypeCommand ParseBlockingPop(CommandArguments args, DataTypeCommandSpec spec)
        {
            double timeout = Timeout(args, args.Count - 1);
            ListMultiPopRequest request = new ListMultiPopRequest
            {
                Keys = args.Keys(1, args.Count - 2),
                End = spec.Name == "BLPOP" ? ListEndEnum.Left : ListEndEnum.Right,
                Count = 1
            };
            DataTypeCommand cmd = new DataTypeCommand<ListMultiPopRequest, ListMultiPopResult>(spec, request,
                (e, c, r, t) => e.ListMultiPopAsync(c, r, t), ListReplies.BlockingPop);
            cmd.BlockTimeoutSeconds = timeout;
            return cmd;
        }

        private static DataTypeCommand ParseMoveMany(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool blocking = spec.Name == "BLMOVEM";
            ListMoveManyRequest request = new ListMoveManyRequest { Source = args.Key(1), Destination = args.Key(2), From = End(args, 3), To = End(args, 4) };
            double? timeout = null;
            int first = 5;
            if (blocking)
            {
                timeout = Timeout(args, 5);
                first = 6;
            }
            int remaining = args.Count - first;
            if (remaining != 0)
            {
                if (remaining != 3) throw new CommandException(RedisErrors.Syntax);
                if (args.Is(first, "COUNT")) request.CountMode = ListMoveCountModeEnum.UpTo;
                else if (args.Is(first, "EXACTLY")) request.CountMode = ListMoveCountModeEnum.Exactly;
                else throw new CommandException(RedisErrors.Syntax);
                request.Count = args.LongInRange(first + 1, 1, Int64.MaxValue, CountNotPositive);
                if (args.Is(first + 2, "OBO")) request.Order = ListMoveOrderEnum.OneByOne;
                else if (args.Is(first + 2, "BULK")) request.Order = ListMoveOrderEnum.Bulk;
                else throw new CommandException(RedisErrors.Syntax);
            }
            DataTypeCommand cmd = new DataTypeCommand<ListMoveManyRequest, ListElementsResult>(spec, request,
                (e, c, r, t) => e.ListMoveManyAsync(c, r, t), ListReplies.MoveMany);
            cmd.BlockTimeoutSeconds = timeout;
            return cmd;
        }

        private static ListEndEnum End(CommandArguments args, int index)
        {
            if (args.Is(index, "LEFT")) return ListEndEnum.Left;
            if (args.Is(index, "RIGHT")) return ListEndEnum.Right;
            throw new CommandException(RedisErrors.Syntax);
        }

        private static double Timeout(CommandArguments args, int index)
        {
            return DataTypeCommandParser.ParseTimeoutSeconds(args, index);
        }

        #endregion
    }
}
