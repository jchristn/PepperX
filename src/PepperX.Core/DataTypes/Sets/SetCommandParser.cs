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
            new DataTypeCommandSpec("SSCAN", -3, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.ReadOnly, ParseScan),
            new DataTypeCommandSpec("SADDEX", -5, DataTypeFamilyEnum.Set, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseAddEx),
            new DataTypeCommandSpec("SEXPIRE", -6, DataTypeFamilyEnum.Set, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("SPEXPIRE", -6, DataTypeFamilyEnum.Set, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("SEXPIREAT", -6, DataTypeFamilyEnum.Set, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("SPEXPIREAT", -6, DataTypeFamilyEnum.Set, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("STTL", -5, DataTypeFamilyEnum.Set, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("SPTTL", -5, DataTypeFamilyEnum.Set, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("SEXPIRETIME", -5, DataTypeFamilyEnum.Set, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("SPEXPIRETIME", -5, DataTypeFamilyEnum.Set, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("SPERSIST", -5, DataTypeFamilyEnum.Set, _WriteFast, ParsePersist)
        };

        /// <summary>
        /// The largest absolute member expiry Redis accepts, in Unix milliseconds (<c>SUBEXPIRE_MAX_ABS_TIME_MSEC</c>,
        /// 2^46 - 1, shared with hash fields). Engines refuse a relative expiry that lands past it with
        /// <see cref="RedisErrors.InvalidExpireTime"/>.
        /// </summary>
        public static long MaxMemberExpiryUnixMs => HashCommandParser.MaxFieldExpiryUnixMs;

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum _ReadFast = DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast;
        private const DataTypeCommandFlagsEnum _WriteOom = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private const DataTypeCommandFlagsEnum _ReadMovable = DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys;
        private const DataTypeCommandFlagsEnum _WriteFast = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast;

        private static string LimitNegative => "ERR LIMIT can't be negative";
        private static string ExpireNegative => "ERR invalid expire time, must be >= 0";
        private static string MembersMissingOrMisplaced => "ERR Mandatory argument MEMBERS is missing or not at the right position";
        private static string NumMembersNotPositive => "ERR Number of members must be a positive integer";
        private static string NumMembersMismatch => "ERR The `nummembers` parameter must match the number of arguments";
        private static string MembersRepeated => "ERR MEMBERS keyword specified multiple times";
        private static string MembersMissing => "ERR missing MEMBERS argument";
        private static string MembersTooShort => "ERR MEMBERS requires at least nummembers and one member argument";
        private static string NumMembersNotPositiveExpire => "ERR Parameter `numMembers` should be greater than 0";
        private static string NumMembersInvalid => "ERR invalid number of members";
        private static string WrongArgumentCountBare => "ERR wrong number of arguments";
        private static string MultipleConditions => "ERR Multiple condition flags specified";
        private static string MissingExpireTime => "ERR missing expire time";
        private static string OneOfAddEx => "ERR Only one of EX, PX, EXAT, PXAT or KEEPTTL arguments can be specified";
        private static string OneOfAddCondition => "ERR Only one of MXX or MNX arguments can be specified";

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
                else if (request.Operation == SetOperationEnum.Union && args.Is(i, "APPROX"))
                {
                    // Redis estimates the count then. PepperX accepts the option and counts exactly.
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


        private static DataTypeCommand ParseAddEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetAddExRequest request = new SetAddExRequest { Key = args.Key(1) };
            bool sawMembers = false;
            bool sawExpiration = false;
            bool sawCondition = false;
            for (int i = 2; i < args.Count; i++)
            {
                ExpirationKindEnum kind;
                if (args.Is(i, "MEMBERS"))
                {
                    if (sawMembers) throw new CommandException(MembersRepeated);
                    if (i + 1 >= args.Count) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
                    long numMembers;
                    if (!CommandArguments.TryParseLong(args.Span(i + 1), out numMembers) || numMembers < 1 || numMembers > Int32.MaxValue)
                        throw new CommandException(NumMembersInvalid);
                    if (numMembers > args.Count - i - 2) throw new CommandException(WrongArgumentCountBare);
                    request.Members = args.BytesList(i + 2, (int)numMembers);
                    sawMembers = true;
                    i += 1 + (int)numMembers;
                }
                else if (TryExpirationToken(args, i, out kind))
                {
                    if (sawExpiration) throw new CommandException(OneOfAddEx);
                    if (i + 1 >= args.Count) throw new CommandException(MissingExpireTime);
                    sawExpiration = true;
                    request.Expiration = ExpireTime(args, i + 1, kind, spec.Name);
                    i++;
                }
                else if (args.Is(i, "KEEPTTL"))
                {
                    if (sawExpiration) throw new CommandException(OneOfAddEx);
                    sawExpiration = true;
                    request.Expiration = ExpirationSpec.KeepTtl;
                }
                else if (args.Is(i, "MXX") || args.Is(i, "MNX"))
                {
                    if (sawCondition) throw new CommandException(OneOfAddCondition);
                    sawCondition = true;
                    request.Condition = args.Is(i, "MNX") ? SetMemberAddConditionEnum.IfNoneExist : SetMemberAddConditionEnum.IfAllExist;
                }
                else
                {
                    throw new CommandException("ERR unknown argument: " + args.Text(i));
                }
            }
            if (!sawMembers) throw new CommandException(MembersMissing);
            return new DataTypeCommand<SetAddExRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.SetAddExAsync(c, r, t), SetReplies.AddEx);
        }

        private static DataTypeCommand ParseExpire(CommandArguments args, DataTypeCommandSpec spec)
        {
            ExpirationKindEnum kind;
            switch (spec.Name)
            {
                case "SEXPIRE": kind = ExpirationKindEnum.Seconds; break;
                case "SPEXPIRE": kind = ExpirationKindEnum.Milliseconds; break;
                case "SEXPIREAT": kind = ExpirationKindEnum.UnixSeconds; break;
                default: kind = ExpirationKindEnum.UnixMilliseconds; break;
            }
            SetMemberExpireRequest request = new SetMemberExpireRequest { Key = args.Key(1), Expiration = ExpireTime(args, 2, kind, spec.Name) };
            bool sawMembers = false;
            bool multipleConditions = false;
            for (int i = 3; i < args.Count; i++)
            {
                ExpiryConditionEnum condition;
                if (args.Is(i, "MEMBERS"))
                {
                    if (sawMembers) throw new CommandException(MembersRepeated);
                    if (i >= args.Count - 2) throw new CommandException(MembersTooShort);
                    long numMembers;
                    if (!CommandArguments.TryParseLong(args.Span(i + 1), out numMembers) || numMembers < 1 || numMembers > Int32.MaxValue)
                        throw new CommandException(NumMembersNotPositiveExpire);
                    if (numMembers > args.Count - i - 2) throw new CommandException(WrongArgumentCountBare);
                    request.Members = args.BytesList(i + 2, (int)numMembers);
                    sawMembers = true;
                    i += 1 + (int)numMembers;
                }
                else if (TryCondition(args, i, out condition))
                {
                    // Redis collects the flags and refuses two different ones only after the whole parse, so a
                    // flag given twice is accepted and a missing MEMBERS is reported first.
                    if (request.Condition != ExpiryConditionEnum.Always && request.Condition != condition) multipleConditions = true;
                    request.Condition = condition;
                }
                else
                {
                    throw new CommandException("ERR unknown argument: " + args.Text(i));
                }
            }
            if (!sawMembers) throw new CommandException(MembersMissing);
            if (multipleConditions) throw new CommandException(MultipleConditions);
            return new DataTypeCommand<SetMemberExpireRequest, SetMemberCodesResult>(spec, request,
                (e, c, r, t) => e.SetMemberExpireAsync(c, r, t), SetReplies.Expire);
        }

        private static DataTypeCommand ParseExpiry(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetMembersRequest request = new SetMembersRequest { Key = args.Key(1), Members = FixedMembers(args) };
            Func<SetMembersRequest, SetMemberExpiryResult, ReplyProtocolEnum, CommandReply> reply;
            switch (spec.Name)
            {
                case "STTL": reply = SetReplies.TimeToLive; break;
                case "SPTTL": reply = SetReplies.TimeToLiveMs; break;
                case "SEXPIRETIME": reply = SetReplies.ExpireTime; break;
                default: reply = SetReplies.ExpireTimeMs; break;
            }
            return new DataTypeCommand<SetMembersRequest, SetMemberExpiryResult>(spec, request,
                (e, c, r, t) => e.SetMemberExpiryAsync(c, r, t), reply);
        }

        private static DataTypeCommand ParsePersist(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetMembersRequest request = new SetMembersRequest { Key = args.Key(1), Members = FixedMembers(args) };
            return new DataTypeCommand<SetMembersRequest, SetMemberCodesResult>(spec, request,
                (e, c, r, t) => e.SetMemberPersistAsync(c, r, t), SetReplies.Persist);
        }

        /// <summary>
        /// <c>MEMBERS nummembers member ...</c> at index 2 to the end (<c>STTL</c> and its variants, <c>SPERSIST</c>).
        /// </summary>
        private static List<byte[]> FixedMembers(CommandArguments args)
        {
            if (!args.Is(2, "MEMBERS")) throw new CommandException(MembersMissingOrMisplaced);
            long numMembers;
            if (!CommandArguments.TryParseLong(args.Span(3), out numMembers) || numMembers < 1) throw new CommandException(NumMembersNotPositive);
            if (numMembers != args.Count - 4) throw new CommandException(NumMembersMismatch);
            return args.BytesList(4, args.Count - 4);
        }

        private static bool TryExpirationToken(CommandArguments args, int index, out ExpirationKindEnum kind)
        {
            kind = ExpirationKindEnum.None;
            if (args.Is(index, "EX")) kind = ExpirationKindEnum.Seconds;
            else if (args.Is(index, "PX")) kind = ExpirationKindEnum.Milliseconds;
            else if (args.Is(index, "EXAT")) kind = ExpirationKindEnum.UnixSeconds;
            else if (args.Is(index, "PXAT")) kind = ExpirationKindEnum.UnixMilliseconds;
            return kind != ExpirationKindEnum.None;
        }

        private static bool TryCondition(CommandArguments args, int index, out ExpiryConditionEnum condition)
        {
            condition = ExpiryConditionEnum.Always;
            if (args.Is(index, "NX")) condition = ExpiryConditionEnum.IfNoExpiry;
            else if (args.Is(index, "XX")) condition = ExpiryConditionEnum.IfHasExpiry;
            else if (args.Is(index, "GT")) condition = ExpiryConditionEnum.IfGreater;
            else if (args.Is(index, "LT")) condition = ExpiryConditionEnum.IfLess;
            return condition != ExpiryConditionEnum.Always;
        }

        /// <summary>
        /// A member expiry time with Redis's static checks (<c>parseSubkeyExpireTime</c>): an integer, not negative,
        /// and (in milliseconds) at most <see cref="MaxMemberExpiryUnixMs"/>. The engine applies the relative check
        /// against its own clock.
        /// </summary>
        private static ExpirationSpec ExpireTime(CommandArguments args, int index, ExpirationKindEnum kind, string name)
        {
            long value = args.Long(index);
            if (value < 0) throw new CommandException(ExpireNegative);
            bool seconds = kind == ExpirationKindEnum.Seconds || kind == ExpirationKindEnum.UnixSeconds;
            long ms = seconds ? (value > MaxMemberExpiryUnixMs / 1000 ? Int64.MaxValue : value * 1000) : value;
            if (ms > MaxMemberExpiryUnixMs) throw new CommandException(RedisErrors.InvalidExpireTime(name));
            return new ExpirationSpec(kind, value);
        }

        #endregion
    }
}
