namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the set commands into requests, with Redis's argument errors. Argument errors that Redis raises only
    /// after looking the key up are the engine's.
    /// </summary>
    public static class SetCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("SADD", -3, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseAdd),
            new DataTypeCommandSpec("SREM", -3, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseRemove),
            new DataTypeCommandSpec("SMEMBERS", 2, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.ReadOnly, ParseMembers),
            new DataTypeCommandSpec("SISMEMBER", 3, DataTypeFamilyEnum.Set, _ReadFast, ParseIsMember),
            new DataTypeCommandSpec("SMISMEMBER", -3, DataTypeFamilyEnum.Set, _ReadFast, ParseIsMembers),
            new DataTypeCommandSpec("SCARD", 2, DataTypeFamilyEnum.Set, _ReadFast, ParseCardinality),
            new DataTypeCommandSpec("SPOP", -2, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParsePop),
            new DataTypeCommandSpec("SRANDMEMBER", -2, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.ReadOnly, ParseRandomMember),
            new DataTypeCommandSpec("SMOVE", 4, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseMove),
            new DataTypeCommandSpec("SINTER", -2, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.ReadOnly, ParseCombine),
            new DataTypeCommandSpec("SUNION", -2, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.ReadOnly, ParseCombine),
            new DataTypeCommandSpec("SDIFF", -2, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.ReadOnly, ParseCombine),
            new DataTypeCommandSpec("SINTERSTORE", -3, DataTypeFamilyEnum.Set, _WriteOom, ParseCombineStore),
            new DataTypeCommandSpec("SUNIONSTORE", -3, DataTypeFamilyEnum.Set, _WriteOom, ParseCombineStore),
            new DataTypeCommandSpec("SDIFFSTORE", -3, DataTypeFamilyEnum.Set, _WriteOom, ParseCombineStore),
            new DataTypeCommandSpec("SINTERCARD", -3, DataTypeFamilyEnum.Set, _ReadMovable, ParseCombineCardinality),
            new DataTypeCommandSpec("SUNIONCARD", -3, DataTypeFamilyEnum.Set, _ReadMovable, ParseCombineCardinality),
            new DataTypeCommandSpec("SDIFFCARD", -3, DataTypeFamilyEnum.Set, _ReadMovable, ParseCombineCardinality),
            new DataTypeCommandSpec("SSCAN", -3, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.ReadOnly, ParseScan)
        };

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum _ReadFast = DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast;
        private const DataTypeCommandFlagsEnum _WriteOom = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private const DataTypeCommandFlagsEnum _ReadMovable = DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys;

        private static string LimitNegative => "ERR LIMIT can't be negative";

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetMembersRequest request = new SetMembersRequest { Key = args.Key(1), Members = args.BytesList(2, args.Count - 2) };
            return new DataTypeCommand<SetMembersRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SetAddAsync(c, r, t), SetReplies.Count);
        }

        private static DataTypeCommand ParseRemove(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetMembersRequest request = new SetMembersRequest { Key = args.Key(1), Members = args.BytesList(2, args.Count - 2) };
            return new DataTypeCommand<SetMembersRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SetRemoveAsync(c, r, t), SetReplies.Count);
        }

        private static DataTypeCommand ParseMembers(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, SetMembersResult>(spec, request,
                (e, c, r, t) => e.SetMembersAsync(c, r, t), SetReplies.Members);
        }

        private static DataTypeCommand ParseIsMember(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetMembersRequest request = new SetMembersRequest { Key = args.Key(1), Members = args.BytesList(2, 1) };
            return new DataTypeCommand<SetMembersRequest, SetContainsResult>(spec, request,
                (e, c, r, t) => e.SetContainsAsync(c, r, t), SetReplies.IsMember);
        }

        private static DataTypeCommand ParseIsMembers(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetMembersRequest request = new SetMembersRequest { Key = args.Key(1), Members = args.BytesList(2, args.Count - 2) };
            return new DataTypeCommand<SetMembersRequest, SetContainsResult>(spec, request,
                (e, c, r, t) => e.SetContainsAsync(c, r, t), SetReplies.IsMembers);
        }

        private static DataTypeCommand ParseCardinality(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SetCardinalityAsync(c, r, t), SetReplies.Cardinality);
        }

        private static DataTypeCommand ParsePop(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetPopRequest request = new SetPopRequest { Key = args.Key(1) };
            if (args.Count > 3) throw new CommandException(RedisErrors.Syntax);
            if (args.Count == 3) request.Count = args.LongInRange(2, 0, Int64.MaxValue, RedisErrors.OutOfRangePositive);
            return new DataTypeCommand<SetPopRequest, SetMembersResult>(spec, request,
                (e, c, r, t) => e.SetPopAsync(c, r, t), SetReplies.Pop);
        }

        private static DataTypeCommand ParseRandomMember(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetRandomMemberRequest request = new SetRandomMemberRequest { Key = args.Key(1) };
            if (args.Count > 3) throw new CommandException(RedisErrors.Syntax);
            if (args.Count == 3) request.Count = HashCommandParser.ParseRandomCount(args, 2);
            return new DataTypeCommand<SetRandomMemberRequest, SetMembersResult>(spec, request,
                (e, c, r, t) => e.SetRandomMemberAsync(c, r, t), SetReplies.RandomMember);
        }

        private static DataTypeCommand ParseMove(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetMoveRequest request = new SetMoveRequest { Source = args.Key(1), Destination = args.Key(2), Member = args.Bytes(3) };
            return new DataTypeCommand<SetMoveRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.SetMoveAsync(c, r, t), SetReplies.Move);
        }

        private static DataTypeCommand ParseCombine(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetCombineRequest request = new SetCombineRequest { Operation = Operation(spec.Name), Keys = args.Keys(1, args.Count - 1) };
            return new DataTypeCommand<SetCombineRequest, SetMembersResult>(spec, request,
                (e, c, r, t) => e.SetCombineAsync(c, r, t), SetReplies.Combine);
        }

        private static DataTypeCommand ParseCombineStore(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetCombineStoreRequest request = new SetCombineStoreRequest { Operation = Operation(spec.Name), Destination = args.Key(1), Keys = args.Keys(2, args.Count - 2) };
            return new DataTypeCommand<SetCombineStoreRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SetCombineStoreAsync(c, r, t), SetReplies.CombineStore);
        }

        private static DataTypeCommand ParseCombineCardinality(CommandArguments args, DataTypeCommandSpec spec)
        {
            long numKeys = args.LongInRange(1, 1, Int64.MaxValue, RedisErrors.NumKeysNotPositive);
            if (numKeys > args.Count - 2) throw new CommandException(RedisErrors.NumKeysTooLarge);
            SetCombineCardinalityRequest request = new SetCombineCardinalityRequest { Operation = Operation(spec.Name), Keys = args.Keys(2, (int)numKeys) };
            for (int i = 2 + (int)numKeys; i < args.Count; i++)
            {
                if (args.Is(i, "LIMIT") && i < args.Count - 1)
                {
                    i++;
                    request.Limit = args.LongInRange(i, 0, Int64.MaxValue, LimitNegative);
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<SetCombineCardinalityRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SetCombineCardinalityAsync(c, r, t), SetReplies.CombineCardinality);
        }

        private static DataTypeCommand ParseScan(CommandArguments args, DataTypeCommandSpec spec)
        {
            MemberScanRequest request = new MemberScanRequest { Key = args.Key(1), Cursor = args.Cursor(2) };
            HashCommandParser.ParseScanOptions(args, 3, request, false);
            return new DataTypeCommand<MemberScanRequest, SetScanResult>(spec, request,
                (e, c, r, t) => e.SetScanAsync(c, r, t), SetReplies.Scan);
        }

        private static SetOperationEnum Operation(string name)
        {
            if (name.StartsWith("SINTER", StringComparison.Ordinal)) return SetOperationEnum.Intersect;
            if (name.StartsWith("SUNION", StringComparison.Ordinal)) return SetOperationEnum.Union;
            return SetOperationEnum.Difference;
        }

        #endregion
    }
}
