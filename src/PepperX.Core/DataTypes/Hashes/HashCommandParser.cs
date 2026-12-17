namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the hash commands into requests, with Redis's argument errors. Argument errors that Redis raises only
    /// after looking the key up (for example <c>WRONGTYPE</c>) are the engine's.
    /// </summary>
    public static class HashCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("HSET", -4, DataTypeFamilyEnum.Hash, _WriteOomFast, ParseSet),
            new DataTypeCommandSpec("HSETNX", 4, DataTypeFamilyEnum.Hash, _WriteOomFast, ParseSetNx),
            new DataTypeCommandSpec("HMSET", -4, DataTypeFamilyEnum.Hash, _WriteOomFast, ParseMultiSet),
            new DataTypeCommandSpec("HGET", 3, DataTypeFamilyEnum.Hash, _ReadFast, ParseGet),
            new DataTypeCommandSpec("HMGET", -3, DataTypeFamilyEnum.Hash, _ReadFast, ParseMultiGet),
            new DataTypeCommandSpec("HGETALL", 2, DataTypeFamilyEnum.Hash, DataTypeCommandFlagsEnum.ReadOnly, ParseGetAll),
            new DataTypeCommandSpec("HKEYS", 2, DataTypeFamilyEnum.Hash, DataTypeCommandFlagsEnum.ReadOnly, ParseKeys),
            new DataTypeCommandSpec("HVALS", 2, DataTypeFamilyEnum.Hash, DataTypeCommandFlagsEnum.ReadOnly, ParseValues),
            new DataTypeCommandSpec("HDEL", -3, DataTypeFamilyEnum.Hash, _WriteFast, ParseDelete),
            new DataTypeCommandSpec("HEXISTS", 3, DataTypeFamilyEnum.Hash, _ReadFast, ParseExists),
            new DataTypeCommandSpec("HLEN", 2, DataTypeFamilyEnum.Hash, _ReadFast, ParseLength),
            new DataTypeCommandSpec("HSTRLEN", 3, DataTypeFamilyEnum.Hash, _ReadFast, ParseStringLength),
            new DataTypeCommandSpec("HINCRBY", 4, DataTypeFamilyEnum.Hash, _WriteOomFast, ParseIncrement),
            new DataTypeCommandSpec("HINCRBYFLOAT", 4, DataTypeFamilyEnum.Hash, _WriteOomFast, ParseIncrementFloat),
            new DataTypeCommandSpec("HRANDFIELD", -2, DataTypeFamilyEnum.Hash, DataTypeCommandFlagsEnum.ReadOnly, ParseRandomField),
            new DataTypeCommandSpec("HSCAN", -3, DataTypeFamilyEnum.Hash, DataTypeCommandFlagsEnum.ReadOnly, ParseScan),
            new DataTypeCommandSpec("HGETDEL", -5, DataTypeFamilyEnum.Hash, _WriteFast, ParseGetDelete),
            new DataTypeCommandSpec("HGETEX", -5, DataTypeFamilyEnum.Hash, _WriteFast, ParseGetEx),
            new DataTypeCommandSpec("HSETEX", -6, DataTypeFamilyEnum.Hash, _WriteOomFast, ParseSetEx),
            new DataTypeCommandSpec("HEXPIRE", -6, DataTypeFamilyEnum.Hash, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("HPEXPIRE", -6, DataTypeFamilyEnum.Hash, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("HEXPIREAT", -6, DataTypeFamilyEnum.Hash, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("HPEXPIREAT", -6, DataTypeFamilyEnum.Hash, _WriteFast, ParseExpire),
            new DataTypeCommandSpec("HTTL", -5, DataTypeFamilyEnum.Hash, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("HPTTL", -5, DataTypeFamilyEnum.Hash, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("HEXPIRETIME", -5, DataTypeFamilyEnum.Hash, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("HPEXPIRETIME", -5, DataTypeFamilyEnum.Hash, _ReadFast, ParseExpiry),
            new DataTypeCommandSpec("HPERSIST", -5, DataTypeFamilyEnum.Hash, _WriteFast, ParsePersist)
        };

        /// <summary>
        /// The largest absolute field expiry Redis accepts, in Unix milliseconds (<c>HFE_MAX_ABS_TIME_MSEC</c>,
        /// 2^46 - 1). Engines refuse a relative expiry that lands past it with
        /// <see cref="RedisErrors.InvalidExpireTime"/>.
        /// </summary>
        public static long MaxFieldExpiryUnixMs => 70368744177663L;

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum _WriteOomFast = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast;
        private const DataTypeCommandFlagsEnum _WriteFast = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast;
        private const DataTypeCommandFlagsEnum _ReadFast = DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast;

        private static string NanOrInfinity => "ERR value is NaN or Infinity";
        private static string ExpireNegative => "ERR invalid expire time, must be >= 0";
        private static string FieldsMissingOrMisplaced => "ERR Mandatory argument FIELDS is missing or not at the right position";
        private static string NumFieldsNotPositive => "ERR Number of fields must be a positive integer";
        private static string NumFieldsMismatch => "ERR The `numfields` parameter must match the number of arguments";
        private static string FieldsRepeated => "ERR FIELDS keyword specified multiple times";
        private static string FieldsMissing => "ERR missing FIELDS argument";
        private static string FieldsTooShort => "ERR FIELDS requires at least numfields and one field argument";
        private static string NumFieldsNotPositiveExpire => "ERR Parameter `numFields` should be greater than 0";
        private static string NumFieldsInvalid => "ERR invalid number of fields";
        private static string WrongArgumentCountBare => "ERR wrong number of arguments";
        private static string MultipleConditions => "ERR Multiple condition flags specified";
        private static string MissingExpireTime => "ERR missing expire time";
        private static string OneOfGetEx => "ERR Only one of EX, PX, EXAT, PXAT or PERSIST arguments can be specified";
        private static string OneOfSetEx => "ERR Only one of EX, PX, EXAT, PXAT or KEEPTTL arguments can be specified";
        private static string OneOfSetCondition => "ERR Only one of FXX or FNX arguments can be specified";
        private static string RangeError => "ERR value is out of range, value must between -9223372036854775807 and 9223372036854775807";
        private static string OutOfRange => "ERR value is out of range";
        private static string NoValuesOnlyInHashScan => "ERR NOVALUES option can only be used in HSCAN";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Parse the <c>SCAN</c>-style options after a cursor (Redis <c>scanGenericCommand</c>): <c>MATCH</c>
        /// (last wins, <c>*</c> means no pattern), <c>COUNT</c> (at least 1), and <c>NOVALUES</c> (hashes only).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="first">Index of the first option.</param>
        /// <param name="request">Request to fill.</param>
        /// <param name="allowNoValues">Whether <c>NOVALUES</c> is allowed.</param>
        internal static void ParseScanOptions(CommandArguments args, int first, MemberScanRequest request, bool allowNoValues)
        {
            for (int i = first; i < args.Count; i++)
            {
                int remaining = args.Count - i;
                if (remaining >= 2 && args.Is(i, "COUNT"))
                {
                    long count = args.Long(i + 1);
                    if (count < 1) throw new CommandException(RedisErrors.Syntax);
                    request.Count = count;
                    i++;
                }
                else if (remaining >= 2 && args.Is(i, "MATCH"))
                {
                    byte[] pattern = args.Bytes(i + 1);
                    request.Pattern = (pattern.Length == 1 && pattern[0] == (byte)'*') ? null : pattern;
                    i++;
                }
                else if (args.Is(i, "NOVALUES"))
                {
                    if (!allowNoValues) throw new CommandException(NoValuesOnlyInHashScan);
                    request.NoValues = true;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
        }

        /// <summary>
        /// A random-member count (Redis <c>getRangeLongFromObjectOrReply</c> over -LONG_MAX..LONG_MAX).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="index">Index.</param>
        /// <returns>Count.</returns>
        internal static long ParseRandomCount(CommandArguments args, int index)
        {
            long count = args.Long(index);
            if (count < -Int64.MaxValue) throw new CommandException(RangeError);
            return count;
        }

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count % 2 == 1) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            HashSetRequest request = new HashSetRequest { Key = args.Key(1), Fields = Pairs(args, 2) };
            return new DataTypeCommand<HashSetRequest, CountResult>(spec, request,
                (e, c, r, t) => e.HashSetAsync(c, r, t), HashReplies.Set);
        }

        private static DataTypeCommand ParseSetNx(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashSetRequest request = new HashSetRequest { Key = args.Key(1), Fields = Pairs(args, 2), OnlyIfNew = true };
            return new DataTypeCommand<HashSetRequest, CountResult>(spec, request,
                (e, c, r, t) => e.HashSetAsync(c, r, t), HashReplies.SetNx);
        }

        private static DataTypeCommand ParseMultiSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count % 2 == 1) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            HashSetRequest request = new HashSetRequest { Key = args.Key(1), Fields = Pairs(args, 2) };
            return new DataTypeCommand<HashSetRequest, CountResult>(spec, request,
                (e, c, r, t) => e.HashSetAsync(c, r, t), HashReplies.MultiSet);
        }

        private static DataTypeCommand ParseGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldsRequest request = new HashFieldsRequest { Key = args.Key(1), Fields = args.BytesList(2, 1) };
            return new DataTypeCommand<HashFieldsRequest, HashValuesResult>(spec, request,
                (e, c, r, t) => e.HashGetAsync(c, r, t), HashReplies.Get);
        }

        private static DataTypeCommand ParseMultiGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldsRequest request = new HashFieldsRequest { Key = args.Key(1), Fields = args.BytesList(2, args.Count - 2) };
            return new DataTypeCommand<HashFieldsRequest, HashValuesResult>(spec, request,
                (e, c, r, t) => e.HashGetAsync(c, r, t), HashReplies.Values);
        }

        private static DataTypeCommand ParseGetAll(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashGetAllRequest request = new HashGetAllRequest { Key = args.Key(1) };
            return new DataTypeCommand<HashGetAllRequest, HashEntriesResult>(spec, request,
                (e, c, r, t) => e.HashGetAllAsync(c, r, t), HashReplies.GetAll);
        }

        private static DataTypeCommand ParseKeys(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashGetAllRequest request = new HashGetAllRequest { Key = args.Key(1), IncludeValues = false };
            return new DataTypeCommand<HashGetAllRequest, HashEntriesResult>(spec, request,
                (e, c, r, t) => e.HashGetAllAsync(c, r, t), HashReplies.GetAll);
        }

        private static DataTypeCommand ParseValues(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashGetAllRequest request = new HashGetAllRequest { Key = args.Key(1), IncludeFields = false };
            return new DataTypeCommand<HashGetAllRequest, HashEntriesResult>(spec, request,
                (e, c, r, t) => e.HashGetAllAsync(c, r, t), HashReplies.GetAll);
        }

        private static DataTypeCommand ParseDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldsRequest request = new HashFieldsRequest { Key = args.Key(1), Fields = args.BytesList(2, args.Count - 2) };
            return new DataTypeCommand<HashFieldsRequest, CountResult>(spec, request,
                (e, c, r, t) => e.HashDeleteAsync(c, r, t), HashReplies.Count);
        }

        private static DataTypeCommand ParseExists(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldRequest request = new HashFieldRequest { Key = args.Key(1), Field = args.Bytes(2) };
            return new DataTypeCommand<HashFieldRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.HashExistsAsync(c, r, t), HashReplies.Exists);
        }

        private static DataTypeCommand ParseLength(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => e.HashLengthAsync(c, r, t), HashReplies.Length);
        }

        private static DataTypeCommand ParseStringLength(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldRequest request = new HashFieldRequest { Key = args.Key(1), Field = args.Bytes(2) };
            return new DataTypeCommand<HashFieldRequest, CountResult>(spec, request,
                (e, c, r, t) => e.HashStringLengthAsync(c, r, t), HashReplies.StringLength);
        }

        private static DataTypeCommand ParseIncrement(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashIncrementRequest request = new HashIncrementRequest { Key = args.Key(1), Field = args.Bytes(2), Delta = args.Long(3) };
            return new DataTypeCommand<HashIncrementRequest, HashIncrementResult>(spec, request,
                (e, c, r, t) => e.HashIncrementAsync(c, r, t), HashReplies.Increment);
        }

        private static DataTypeCommand ParseIncrementFloat(CommandArguments args, DataTypeCommandSpec spec)
        {
            double delta = args.Double(3);
            if (Double.IsInfinity(delta)) throw new CommandException(NanOrInfinity);
            HashIncrementFloatRequest request = new HashIncrementFloatRequest { Key = args.Key(1), Field = args.Bytes(2), Delta = delta, DeltaText = args.Bytes(3) };
            return new DataTypeCommand<HashIncrementFloatRequest, HashIncrementFloatResult>(spec, request,
                (e, c, r, t) => e.HashIncrementFloatAsync(c, r, t), HashReplies.IncrementFloat);
        }

        private static DataTypeCommand ParseRandomField(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashRandomFieldRequest request = new HashRandomFieldRequest { Key = args.Key(1) };
            if (args.Count >= 3)
            {
                long count = ParseRandomCount(args, 2);
                if (args.Count > 4 || (args.Count == 4 && !args.Is(3, "WITHVALUES"))) throw new CommandException(RedisErrors.Syntax);
                if (args.Count == 4)
                {
                    if (count < -(Int64.MaxValue / 2) || count > Int64.MaxValue / 2) throw new CommandException(OutOfRange);
                    request.WithValues = true;
                }
                request.Count = count;
            }
            return new DataTypeCommand<HashRandomFieldRequest, HashEntriesResult>(spec, request,
                (e, c, r, t) => e.HashRandomFieldAsync(c, r, t), HashReplies.RandomField);
        }

        private static DataTypeCommand ParseScan(CommandArguments args, DataTypeCommandSpec spec)
        {
            MemberScanRequest request = new MemberScanRequest { Key = args.Key(1), Cursor = args.Cursor(2) };
            ParseScanOptions(args, 3, request, true);
            return new DataTypeCommand<MemberScanRequest, HashScanResult>(spec, request,
                (e, c, r, t) => e.HashScanAsync(c, r, t), HashReplies.Scan);
        }

        private static DataTypeCommand ParseGetDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldsRequest request = new HashFieldsRequest { Key = args.Key(1), Fields = FixedFields(args) };
            return new DataTypeCommand<HashFieldsRequest, HashValuesResult>(spec, request,
                (e, c, r, t) => e.HashGetDeleteAsync(c, r, t), HashReplies.Values);
        }

        private static DataTypeCommand ParseExpiry(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldsRequest request = new HashFieldsRequest { Key = args.Key(1), Fields = FixedFields(args) };
            Func<HashFieldsRequest, HashFieldExpiryResult, ReplyProtocolEnum, CommandReply> reply;
            switch (spec.Name)
            {
                case "HTTL": reply = HashReplies.TimeToLive; break;
                case "HPTTL": reply = HashReplies.TimeToLiveMs; break;
                case "HEXPIRETIME": reply = HashReplies.ExpireTime; break;
                default: reply = HashReplies.ExpireTimeMs; break;
            }
            return new DataTypeCommand<HashFieldsRequest, HashFieldExpiryResult>(spec, request,
                (e, c, r, t) => e.HashFieldExpiryAsync(c, r, t), reply);
        }

        private static DataTypeCommand ParsePersist(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashFieldsRequest request = new HashFieldsRequest { Key = args.Key(1), Fields = FixedFields(args) };
            return new DataTypeCommand<HashFieldsRequest, HashFieldCodesResult>(spec, request,
                (e, c, r, t) => e.HashFieldPersistAsync(c, r, t), HashReplies.Codes);
        }

        private static DataTypeCommand ParseExpire(CommandArguments args, DataTypeCommandSpec spec)
        {
            ExpirationKindEnum kind;
            switch (spec.Name)
            {
                case "HEXPIRE": kind = ExpirationKindEnum.Seconds; break;
                case "HPEXPIRE": kind = ExpirationKindEnum.Milliseconds; break;
                case "HEXPIREAT": kind = ExpirationKindEnum.UnixSeconds; break;
                default: kind = ExpirationKindEnum.UnixMilliseconds; break;
            }
            HashFieldExpireRequest request = new HashFieldExpireRequest { Key = args.Key(1), Expiration = ExpireTime(args, 2, kind, spec.Name) };
            bool sawFields = false;
            for (int i = 3; i < args.Count; i++)
            {
                ExpiryConditionEnum condition;
                if (args.Is(i, "FIELDS"))
                {
                    if (sawFields) throw new CommandException(FieldsRepeated);
                    if (i + 2 >= args.Count) throw new CommandException(FieldsTooShort);
                    long numFields;
                    if (!CommandArguments.TryParseLong(args.Span(i + 1), out numFields) || numFields < 1 || numFields > Int32.MaxValue)
                        throw new CommandException(NumFieldsNotPositiveExpire);
                    if (numFields > args.Count - i - 2) throw new CommandException(WrongArgumentCountBare);
                    request.Fields = args.BytesList(i + 2, (int)numFields);
                    sawFields = true;
                    i += 1 + (int)numFields;
                }
                else if (TryCondition(args, i, out condition))
                {
                    if (request.Condition != ExpiryConditionEnum.Always && request.Condition != condition) throw new CommandException(MultipleConditions);
                    request.Condition = condition;
                }
                else
                {
                    throw new CommandException("ERR unknown argument: " + args.Text(i));
                }
            }
            if (!sawFields) throw new CommandException(FieldsMissing);
            return new DataTypeCommand<HashFieldExpireRequest, HashFieldCodesResult>(spec, request,
                (e, c, r, t) => e.HashFieldExpireAsync(c, r, t), HashReplies.Expire);
        }

        private static DataTypeCommand ParseGetEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashGetExRequest request = new HashGetExRequest { Key = args.Key(1) };
            bool sawFields = false;
            bool sawExpiration = false;
            for (int i = 2; i < args.Count; i++)
            {
                ExpirationKindEnum kind;
                if (TryExpirationToken(args, i, out kind) || args.Is(i, "PERSIST"))
                {
                    if (sawExpiration) throw new CommandException(OneOfGetEx);
                    sawExpiration = true;
                    if (args.Is(i, "PERSIST"))
                    {
                        request.Expiration = ExpirationSpec.Persist;
                        continue;
                    }
                    if (i + 1 >= args.Count) throw new CommandException(MissingExpireTime);
                    request.Expiration = ExpireTime(args, i + 1, kind, spec.Name);
                    i++;
                }
                else if (args.Is(i, "FIELDS"))
                {
                    if (sawFields) throw new CommandException(FieldsRepeated);
                    request.Fields = FlexibleFields(args, i, 1, spec.Name);
                    sawFields = true;
                    i += 1 + request.Fields.Count;
                }
                else
                {
                    throw new CommandException("ERR unknown argument: " + args.Text(i));
                }
            }
            if (!sawFields) throw new CommandException(FieldsMissing);
            return new DataTypeCommand<HashGetExRequest, HashValuesResult>(spec, request,
                (e, c, r, t) => e.HashGetExAsync(c, r, t), HashReplies.GetEx);
        }

        private static DataTypeCommand ParseSetEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            HashSetExRequest request = new HashSetExRequest { Key = args.Key(1) };
            bool sawFields = false;
            bool sawExpiration = false;
            bool sawCondition = false;
            for (int i = 2; i < args.Count; i++)
            {
                ExpirationKindEnum kind;
                if (args.Is(i, "FNX") || args.Is(i, "FXX"))
                {
                    if (sawCondition) throw new CommandException(OneOfSetCondition);
                    sawCondition = true;
                    request.Condition = args.Is(i, "FNX") ? HashFieldSetConditionEnum.IfNoneExist : HashFieldSetConditionEnum.IfAllExist;
                }
                else if (TryExpirationToken(args, i, out kind) || args.Is(i, "KEEPTTL"))
                {
                    if (sawExpiration) throw new CommandException(OneOfSetEx);
                    sawExpiration = true;
                    if (args.Is(i, "KEEPTTL"))
                    {
                        request.Expiration = ExpirationSpec.KeepTtl;
                        continue;
                    }
                    if (i + 1 >= args.Count) throw new CommandException(MissingExpireTime);
                    request.Expiration = ExpireTime(args, i + 1, kind, spec.Name);
                    i++;
                }
                else if (args.Is(i, "FIELDS"))
                {
                    if (sawFields) throw new CommandException(FieldsRepeated);
                    List<byte[]> flat = FlexibleFields(args, i, 2, spec.Name);
                    List<HashFieldEntry> fields = new List<HashFieldEntry>(flat.Count / 2);
                    for (int f = 0; f < flat.Count; f += 2) fields.Add(new HashFieldEntry(flat[f], flat[f + 1]));
                    request.Fields = fields;
                    sawFields = true;
                    i += 1 + flat.Count;
                }
                else
                {
                    throw new CommandException("ERR unknown argument: " + args.Text(i));
                }
            }
            if (!sawFields) throw new CommandException(FieldsMissing);
            return new DataTypeCommand<HashSetExRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.HashSetExAsync(c, r, t), HashReplies.SetEx);
        }

        private static List<HashFieldEntry> Pairs(CommandArguments args, int start)
        {
            List<HashFieldEntry> fields = new List<HashFieldEntry>((args.Count - start) / 2);
            for (int i = start; i + 1 < args.Count; i += 2) fields.Add(new HashFieldEntry(args.Bytes(i), args.Bytes(i + 1)));
            return fields;
        }

        /// <summary>
        /// <c>FIELDS numfields field ...</c> at index 2 to the end (<c>HGETDEL</c>, <c>HTTL</c>, <c>HPERSIST</c>).
        /// </summary>
        private static List<byte[]> FixedFields(CommandArguments args)
        {
            if (!args.Is(2, "FIELDS")) throw new CommandException(FieldsMissingOrMisplaced);
            long numFields;
            if (!CommandArguments.TryParseLong(args.Span(3), out numFields) || numFields < 1) throw new CommandException(NumFieldsNotPositive);
            if (numFields != args.Count - 4) throw new CommandException(NumFieldsMismatch);
            return args.BytesList(4, args.Count - 4);
        }

        /// <summary>
        /// <c>FIELDS numfields ...</c> anywhere among the options (<c>HGETEX</c>, <c>HSETEX</c>); returns the
        /// <paramref name="width"/> arguments per field, flat.
        /// </summary>
        private static List<byte[]> FlexibleFields(CommandArguments args, int index, int width, string name)
        {
            if (index + 1 >= args.Count) throw new CommandException(RedisErrors.WrongArgumentCount(name));
            long numFields;
            if (!CommandArguments.TryParseLong(args.Span(index + 1), out numFields) || numFields < 1 || numFields > Int32.MaxValue)
                throw new CommandException(NumFieldsInvalid);
            if (numFields * width > args.Count - index - 2) throw new CommandException(WrongArgumentCountBare);
            return args.BytesList(index + 2, (int)numFields * width);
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
        /// A field expiry time with Redis's static checks: an integer, not negative, and (in milliseconds) at most
        /// <see cref="MaxFieldExpiryUnixMs"/>. The engine applies the relative check against its own clock.
        /// </summary>
        private static ExpirationSpec ExpireTime(CommandArguments args, int index, ExpirationKindEnum kind, string name)
        {
            long value = args.Long(index);
            if (value < 0) throw new CommandException(ExpireNegative);
            bool seconds = kind == ExpirationKindEnum.Seconds || kind == ExpirationKindEnum.UnixSeconds;
            long ms = seconds ? (value > MaxFieldExpiryUnixMs / 1000 ? Int64.MaxValue : value * 1000) : value;
            if (ms > MaxFieldExpiryUnixMs) throw new CommandException(RedisErrors.InvalidExpireTime(name));
            return new ExpirationSpec(kind, value);
        }

        #endregion
    }
}
