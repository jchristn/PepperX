namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the string commands into requests, with Redis's argument errors. Arity is checked by
    /// <see cref="DataTypeCommandParser"/> before these run; option grammars, the order in which Redis reports
    /// errors, and the error texts follow Redis 8.12.1.
    /// </summary>
    public static class StringCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("GET", 2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseGet),
            new DataTypeCommandSpec("SET", -3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseSet),
            new DataTypeCommandSpec("SETNX", 3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseSetNx),
            new DataTypeCommandSpec("SETEX", 4, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseSetEx),
            new DataTypeCommandSpec("PSETEX", 4, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseSetEx),
            new DataTypeCommandSpec("GETEX", -2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseGetEx),
            new DataTypeCommandSpec("GETSET", 3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseGetSet),
            new DataTypeCommandSpec("GETDEL", 2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseGetDel),
            new DataTypeCommandSpec("MGET", -2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseMultiGet),
            new DataTypeCommandSpec("MSET", -3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseMultiSet),
            new DataTypeCommandSpec("MSETNX", -3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseMultiSet),
            new DataTypeCommandSpec("MSETEX", -4, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.MovableKeys, ParseMultiSetEx),
            new DataTypeCommandSpec("STRLEN", 2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseLength),
            new DataTypeCommandSpec("APPEND", 3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseAppend),
            new DataTypeCommandSpec("GETRANGE", 4, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.ReadOnly, ParseGetRange),
            new DataTypeCommandSpec("SUBSTR", 4, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.ReadOnly, ParseGetRange),
            new DataTypeCommandSpec("SETRANGE", 4, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseSetRange),
            new DataTypeCommandSpec("INCR", 2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseIncrement),
            new DataTypeCommandSpec("DECR", 2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseIncrement),
            new DataTypeCommandSpec("INCRBY", 3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseIncrement),
            new DataTypeCommandSpec("DECRBY", 3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseIncrement),
            new DataTypeCommandSpec("INCRBYFLOAT", 3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseIncrementFloat),
            new DataTypeCommandSpec("INCREX", -2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseIncrementEx),
            new DataTypeCommandSpec("LCS", -3, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.ReadOnly, ParseLcs),
            new DataTypeCommandSpec("DELEX", -2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseDeleteIf),
            new DataTypeCommandSpec("DIGEST", 2, DataTypeFamilyEnum.String, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseDigest)
        };

        #endregion

        #region Private-Members

        private static string DigestLength => "ERR must be exactly 16 hexadecimal characters";
        private static string InvalidNumKeys => "ERR invalid numkeys value";
        private static string WrongPairCount => "ERR wrong number of key-value pairs";
        private static string OffsetOutOfRange => "ERR offset is out of range";
        private static string DecrementOverflow => "ERR decrement would overflow";
        private static string LcsLengthAndIndexes => "ERR If you want both the length and indexes, please just use IDX.";
        private static string InvalidDeleteCondition => "ERR Invalid condition. Use IFEQ, IFNE, IFDEQ, or IFDNE";
        private static string IncrementNotInteger => "ERR Increment is not an integer or out of range";
        private static string IncrementNotFloat => "ERR Increment is not a valid float";
        private static string IncrementInfinite => "ERR BYFLOAT increment cannot be Infinity";
        private static string BoundsReversed => "ERR LBOUND can't be greater than UBOUND";
        private static string EnxWithoutExpiration => "ERR ENX flag requires an expiration";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Validate an expiry value the way Redis's <c>getExpireMillisecondsOrReply</c> does for <c>SET</c>,
        /// <c>GETEX</c>, <c>SETEX</c>, and the rest: a 64-bit integer (else the not-an-integer error), positive, and
        /// with no overflow once converted to milliseconds and, for relative times, added to now.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="index">Index of the value.</param>
        /// <param name="kind">Expiry kind.</param>
        /// <param name="command">Command name for the error text.</param>
        /// <returns>The expiration.</returns>
        internal static ExpirationSpec PositiveExpiration(CommandArguments args, int index, ExpirationKindEnum kind, string command)
        {
            long value = args.Long(index);
            bool seconds = kind == ExpirationKindEnum.Seconds || kind == ExpirationKindEnum.UnixSeconds;
            if (value <= 0 || (seconds && value > Int64.MaxValue / 1000)) throw new CommandException(RedisErrors.InvalidExpireTime(command));
            long ms = seconds ? value * 1000 : value;
            if (kind == ExpirationKindEnum.Seconds || kind == ExpirationKindEnum.Milliseconds)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (ms > Int64.MaxValue - now) throw new CommandException(RedisErrors.InvalidExpireTime(command));
            }
            return new ExpirationSpec(kind, value);
        }

        /// <summary>
        /// The expiry kind for an <c>EX</c>, <c>PX</c>, <c>EXAT</c>, or <c>PXAT</c> token, or
        /// <see cref="ExpirationKindEnum.None"/>.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="index">Index of the token.</param>
        /// <returns>Kind.</returns>
        internal static ExpirationKindEnum ExpiryToken(CommandArguments args, int index)
        {
            if (args.Is(index, "EX")) return ExpirationKindEnum.Seconds;
            if (args.Is(index, "PX")) return ExpirationKindEnum.Milliseconds;
            if (args.Is(index, "EXAT")) return ExpirationKindEnum.UnixSeconds;
            if (args.Is(index, "PXAT")) return ExpirationKindEnum.UnixMilliseconds;
            return ExpirationKindEnum.None;
        }

        /// <summary>
        /// Redis <c>string2ld</c> as used for float increments: no leading whitespace, the whole argument consumed,
        /// not NaN. Values past the double range become infinity or zero.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="index">Index.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when valid.</returns>
        internal static bool TryParseLongDouble(CommandArguments args, int index, out double value)
        {
            value = 0;
            ReadOnlySpan<byte> s = args.Span(index);
            if (s.Length == 0) return false;
            byte first = s[0];
            if (first == ' ' || (first >= '\t' && first <= '\r')) return false;
            return RedisDouble.TryParseLoose(s, out value);
        }

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, StringValueResult>(spec, request,
                (e, c, r, t) => e.StringGetAsync(c, r, t), StringReplies.Value);
        }

        private static DataTypeCommand ParseSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringSetRequest request = new StringSetRequest { Key = args.Key(1), Value = args.Take(2) };
            ExpirationKindEnum kind = ExpirationKindEnum.None;
            int expireIndex = -1;
            for (int j = 3; j < args.Count; j++)
            {
                bool hasNext = j + 1 < args.Count;
                StringConditionEnum condition = ConditionToken(args, j);
                ExpirationKindEnum expiry = ExpiryToken(args, j);
                if (args.Is(j, "NX") && (request.Condition == StringConditionEnum.Always || request.Condition == StringConditionEnum.IfNotExists))
                {
                    request.Condition = StringConditionEnum.IfNotExists;
                }
                else if (args.Is(j, "XX") && (request.Condition == StringConditionEnum.Always || request.Condition == StringConditionEnum.IfExists))
                {
                    request.Condition = StringConditionEnum.IfExists;
                }
                else if (condition != StringConditionEnum.Always && hasNext && (request.Condition == StringConditionEnum.Always || request.Condition == condition))
                {
                    request.Condition = condition;
                    request.Comparand = args.Bytes(j + 1);
                    j++;
                }
                else if (args.Is(j, "GET"))
                {
                    request.ReturnOldValue = true;
                }
                else if (args.Is(j, "KEEPTTL") && (kind == ExpirationKindEnum.None || kind == ExpirationKindEnum.KeepTtl))
                {
                    kind = ExpirationKindEnum.KeepTtl;
                }
                else if (expiry != ExpirationKindEnum.None && hasNext && (kind == ExpirationKindEnum.None || kind == expiry))
                {
                    kind = expiry;
                    expireIndex = j + 1;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (kind == ExpirationKindEnum.KeepTtl) request.Expiration = ExpirationSpec.KeepTtl;
            else if (expireIndex > 0) request.Expiration = PositiveExpiration(args, expireIndex, kind, spec.Name);
            request.ConditionError = DigestError(request.Condition, request.Comparand);
            return new DataTypeCommand<StringSetRequest, StringSetResult>(spec, request,
                (e, c, r, t) => e.StringSetAsync(c, r, t), StringReplies.Set);
        }

        private static DataTypeCommand ParseSetNx(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringSetRequest request = new StringSetRequest { Key = args.Key(1), Value = args.Take(2), Condition = StringConditionEnum.IfNotExists };
            return new DataTypeCommand<StringSetRequest, StringSetResult>(spec, request,
                (e, c, r, t) => e.StringSetAsync(c, r, t), StringReplies.SetIfNotExists);
        }

        private static DataTypeCommand ParseSetEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            ExpirationKindEnum kind = spec.Name == "PSETEX" ? ExpirationKindEnum.Milliseconds : ExpirationKindEnum.Seconds;
            StringSetRequest request = new StringSetRequest
            {
                Key = args.Key(1),
                Value = args.Take(3),
                Expiration = PositiveExpiration(args, 2, kind, spec.Name)
            };
            return new DataTypeCommand<StringSetRequest, StringSetResult>(spec, request,
                (e, c, r, t) => e.StringSetAsync(c, r, t), StringReplies.Set);
        }

        private static DataTypeCommand ParseGetEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringGetExRequest request = new StringGetExRequest { Key = args.Key(1) };
            ExpirationKindEnum kind = ExpirationKindEnum.None;
            int expireIndex = -1;
            for (int j = 2; j < args.Count; j++)
            {
                bool hasNext = j + 1 < args.Count;
                ExpirationKindEnum expiry = ExpiryToken(args, j);
                if (args.Is(j, "PERSIST") && (kind == ExpirationKindEnum.None || kind == ExpirationKindEnum.Persist))
                {
                    kind = ExpirationKindEnum.Persist;
                }
                else if (expiry != ExpirationKindEnum.None && hasNext && (kind == ExpirationKindEnum.None || kind == expiry))
                {
                    kind = expiry;
                    expireIndex = j + 1;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (kind == ExpirationKindEnum.Persist)
            {
                request.Expiration = ExpirationSpec.Persist;
            }
            else if (expireIndex > 0)
            {
                try
                {
                    request.Expiration = PositiveExpiration(args, expireIndex, kind, spec.Name);
                }
                catch (CommandException e)
                {
                    request.ExpirationError = e.Message;
                }
            }
            return new DataTypeCommand<StringGetExRequest, StringValueResult>(spec, request,
                (e, c, r, t) => e.StringGetExAsync(c, r, t), StringReplies.GetEx);
        }

        private static DataTypeCommand ParseGetSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringSetRequest request = new StringSetRequest { Key = args.Key(1), Value = args.Take(2), ReturnOldValue = true };
            return new DataTypeCommand<StringSetRequest, StringSetResult>(spec, request,
                (e, c, r, t) => e.StringSetAsync(c, r, t), StringReplies.Set);
        }

        private static DataTypeCommand ParseGetDel(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, StringValueResult>(spec, request,
                (e, c, r, t) => e.StringGetDeleteAsync(c, r, t), StringReplies.Value);
        }

        private static DataTypeCommand ParseMultiGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeysRequest request = new KeysRequest { Keys = args.Keys(1, args.Count - 1) };
            return new DataTypeCommand<KeysRequest, StringMultiGetResult>(spec, request,
                (e, c, r, t) => e.StringMultiGetAsync(c, r, t), StringReplies.MultiGet);
        }

        private static DataTypeCommand ParseMultiSet(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count % 2 == 0) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            StringMultiSetRequest request = new StringMultiSetRequest
            {
                Entries = Pairs(args, 1, (args.Count - 1) / 2),
                Condition = spec.Name == "MSETNX" ? StringConditionEnum.IfNotExists : StringConditionEnum.Always
            };
            if (spec.Name == "MSETNX")
            {
                return new DataTypeCommand<StringMultiSetRequest, StringMultiSetResult>(spec, request,
                    (e, c, r, t) => e.StringMultiSetAsync(c, r, t), StringReplies.MultiSetConditional);
            }
            return new DataTypeCommand<StringMultiSetRequest, StringMultiSetResult>(spec, request,
                (e, c, r, t) => e.StringMultiSetAsync(c, r, t), StringReplies.MultiSet);
        }

        private static DataTypeCommand ParseMultiSetEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            long numKeys;
            if (!CommandArguments.TryParseLong(args.Span(1), out numKeys) || numKeys < 1 || numKeys > Int32.MaxValue) throw new CommandException(InvalidNumKeys);
            if (2 + numKeys * 2 > args.Count) throw new CommandException(WrongPairCount);
            int pairs = (int)numKeys;
            StringMultiSetRequest request = new StringMultiSetRequest { Entries = Pairs(args, 2, pairs) };
            ExpirationKindEnum kind = ExpirationKindEnum.None;
            int expireIndex = -1;
            for (int j = 2 + pairs * 2; j < args.Count; j++)
            {
                bool hasNext = j + 1 < args.Count;
                ExpirationKindEnum expiry = ExpiryToken(args, j);
                if (args.Is(j, "NX") && (request.Condition == StringConditionEnum.Always || request.Condition == StringConditionEnum.IfNotExists))
                {
                    request.Condition = StringConditionEnum.IfNotExists;
                }
                else if (args.Is(j, "XX") && (request.Condition == StringConditionEnum.Always || request.Condition == StringConditionEnum.IfExists))
                {
                    request.Condition = StringConditionEnum.IfExists;
                }
                else if (args.Is(j, "KEEPTTL") && (kind == ExpirationKindEnum.None || kind == ExpirationKindEnum.KeepTtl))
                {
                    kind = ExpirationKindEnum.KeepTtl;
                }
                else if (expiry != ExpirationKindEnum.None && hasNext && (kind == ExpirationKindEnum.None || kind == expiry))
                {
                    kind = expiry;
                    expireIndex = j + 1;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (kind == ExpirationKindEnum.KeepTtl) request.Expiration = ExpirationSpec.KeepTtl;
            else if (expireIndex > 0) request.Expiration = PositiveExpiration(args, expireIndex, kind, spec.Name);
            return new DataTypeCommand<StringMultiSetRequest, StringMultiSetResult>(spec, request,
                (e, c, r, t) => e.StringMultiSetAsync(c, r, t), StringReplies.MultiSetConditional);
        }

        private static DataTypeCommand ParseLength(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StringLengthAsync(c, r, t), StringReplies.Count);
        }

        private static DataTypeCommand ParseAppend(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringAppendRequest request = new StringAppendRequest { Key = args.Key(1), Value = args.Take(2) };
            return new DataTypeCommand<StringAppendRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StringAppendAsync(c, r, t), StringReplies.Append);
        }

        private static DataTypeCommand ParseGetRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringGetRangeRequest request = new StringGetRangeRequest { Key = args.Key(1), Start = args.Long(2), End = args.Long(3) };
            return new DataTypeCommand<StringGetRangeRequest, StringValueResult>(spec, request,
                (e, c, r, t) => e.StringGetRangeAsync(c, r, t), StringReplies.Range);
        }

        private static DataTypeCommand ParseSetRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            long offset = args.Long(2);
            if (offset < 0) throw new CommandException(OffsetOutOfRange);
            StringSetRangeRequest request = new StringSetRangeRequest { Key = args.Key(1), Offset = offset, Value = args.Bytes(3) };
            return new DataTypeCommand<StringSetRangeRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StringSetRangeAsync(c, r, t), StringReplies.SetRange);
        }

        private static DataTypeCommand ParseIncrement(CommandArguments args, DataTypeCommandSpec spec)
        {
            long delta = 1;
            if (spec.Name == "DECR")
            {
                delta = -1;
            }
            else if (spec.Name == "INCRBY")
            {
                delta = args.Long(2);
            }
            else if (spec.Name == "DECRBY")
            {
                long value = args.Long(2);
                if (value == Int64.MinValue) throw new CommandException(DecrementOverflow);
                delta = -value;
            }
            StringIncrementRequest request = new StringIncrementRequest { Key = args.Key(1), Delta = delta };
            return new DataTypeCommand<StringIncrementRequest, StringIncrementResult>(spec, request,
                (e, c, r, t) => e.StringIncrementAsync(c, r, t), StringReplies.Increment);
        }

        private static DataTypeCommand ParseIncrementFloat(CommandArguments args, DataTypeCommandSpec spec)
        {
            double delta;
            if (!TryParseLongDouble(args, 2, out delta)) throw new CommandException(RedisErrors.NotFloat);
            StringIncrementFloatRequest request = new StringIncrementFloatRequest { Key = args.Key(1), Delta = delta, DeltaText = args.Bytes(2) };
            return new DataTypeCommand<StringIncrementFloatRequest, StringIncrementFloatResult>(spec, request,
                (e, c, r, t) => e.StringIncrementFloatAsync(c, r, t), StringReplies.IncrementFloat);
        }

        private static DataTypeCommand ParseIncrementEx(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringIncrementExRequest request = new StringIncrementExRequest { Key = args.Key(1) };
            int incrementIndex = -1;
            int lowerIndex = -1;
            int upperIndex = -1;
            int expireIndex = -1;
            bool saturate = false;
            bool enx = false;
            ExpirationKindEnum kind = ExpirationKindEnum.None;
            for (int j = 2; j < args.Count; j++)
            {
                bool hasNext = j + 1 < args.Count;
                ExpirationKindEnum expiry = ExpiryToken(args, j);
                if ((args.Is(j, "BYINT") || args.Is(j, "BYFLOAT")) && hasNext && incrementIndex < 0)
                {
                    request.IsFloat = args.Is(j, "BYFLOAT");
                    incrementIndex = j + 1;
                    j++;
                }
                else if (args.Is(j, "LBOUND") && hasNext && lowerIndex < 0)
                {
                    lowerIndex = j + 1;
                    j++;
                }
                else if (args.Is(j, "UBOUND") && hasNext && upperIndex < 0)
                {
                    upperIndex = j + 1;
                    j++;
                }
                else if (args.Is(j, "SATURATE") && !saturate)
                {
                    saturate = true;
                }
                else if (args.Is(j, "ENX") && !enx && kind != ExpirationKindEnum.Persist)
                {
                    enx = true;
                }
                else if (args.Is(j, "PERSIST") && kind == ExpirationKindEnum.None && !enx)
                {
                    kind = ExpirationKindEnum.Persist;
                }
                else if (expiry != ExpirationKindEnum.None && hasNext && kind == ExpirationKindEnum.None)
                {
                    kind = expiry;
                    expireIndex = j + 1;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (request.IsFloat)
            {
                if (incrementIndex > 0)
                {
                    double delta;
                    if (!TryParseLongDouble(args, incrementIndex, out delta)) throw new CommandException(IncrementNotFloat);
                    if (Double.IsInfinity(delta)) throw new CommandException(IncrementInfinite);
                    request.FloatDelta = delta;
                }
                if (lowerIndex > 0) request.FloatLowerBound = FloatBound(args, lowerIndex, "LBOUND");
                if (upperIndex > 0) request.FloatUpperBound = FloatBound(args, upperIndex, "UBOUND");
                double lower = request.FloatLowerBound ?? -Double.MaxValue;
                double upper = request.FloatUpperBound ?? Double.MaxValue;
                if (lower > upper) throw new CommandException(BoundsReversed);
            }
            else
            {
                if (incrementIndex > 0) request.IntegerDelta = args.Long(incrementIndex, IncrementNotInteger);
                if (lowerIndex > 0) request.IntegerLowerBound = args.Long(lowerIndex, "ERR LBOUND is not an integer or out of range");
                if (upperIndex > 0) request.IntegerUpperBound = args.Long(upperIndex, "ERR UBOUND is not an integer or out of range");
                if (request.IntegerLowerBound.HasValue && request.IntegerUpperBound.HasValue && request.IntegerLowerBound.Value > request.IntegerUpperBound.Value)
                {
                    throw new CommandException(BoundsReversed);
                }
            }

            if (kind == ExpirationKindEnum.Persist) request.Expiration = ExpirationSpec.Persist;
            else if (expireIndex > 0) request.Expiration = PositiveExpiration(args, expireIndex, kind, spec.Name);
            if (enx && expireIndex < 0) throw new CommandException(EnxWithoutExpiration);
            request.Saturate = saturate;
            request.OnlyIfNoExpiry = enx;
            return new DataTypeCommand<StringIncrementExRequest, StringIncrementExResult>(spec, request,
                (e, c, r, t) => e.StringIncrementExAsync(c, r, t), StringReplies.IncrementEx);
        }

        private static DataTypeCommand ParseLcs(CommandArguments args, DataTypeCommandSpec spec)
        {
            StringLcsRequest request = new StringLcsRequest { FirstKey = args.Key(1), SecondKey = args.Key(2) };
            bool indexes = false;
            bool length = false;
            for (int j = 3; j < args.Count; j++)
            {
                bool hasNext = j + 1 < args.Count;
                if (args.Is(j, "IDX"))
                {
                    indexes = true;
                }
                else if (args.Is(j, "LEN"))
                {
                    length = true;
                }
                else if (args.Is(j, "WITHMATCHLEN"))
                {
                    request.WithMatchLength = true;
                }
                else if (args.Is(j, "MINMATCHLEN") && hasNext)
                {
                    long min = args.Long(j + 1);
                    request.MinMatchLength = min < 0 ? 0 : min;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (indexes && length) throw new CommandException(LcsLengthAndIndexes);
            request.Mode = indexes ? LcsModeEnum.Indexes : (length ? LcsModeEnum.Length : LcsModeEnum.Sequence);
            return new DataTypeCommand<StringLcsRequest, StringLcsResult>(spec, request,
                (e, c, r, t) => e.StringLcsAsync(c, r, t), StringReplies.Lcs);
        }

        private static DataTypeCommand ParseDeleteIf(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count != 2 && args.Count != 4) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            StringDeleteIfRequest request = new StringDeleteIfRequest { Key = args.Key(1) };
            if (args.Count == 4)
            {
                StringConditionEnum condition = ConditionToken(args, 2);
                request.Comparand = args.Bytes(3);
                if (condition == StringConditionEnum.Always)
                {
                    // Never deletes: the engine raises the error when the key holds a string, and a missing key replies 0.
                    request.Condition = StringConditionEnum.IfEqual;
                    request.ConditionError = InvalidDeleteCondition;
                }
                else
                {
                    request.Condition = condition;
                    request.ConditionError = DigestError(request.Condition, request.Comparand);
                }
            }
            return new DataTypeCommand<StringDeleteIfRequest, CountResult>(spec, request,
                (e, c, r, t) => e.StringDeleteIfAsync(c, r, t), StringReplies.DeleteIf);
        }

        private static DataTypeCommand ParseDigest(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, StringDigestResult>(spec, request,
                (e, c, r, t) => e.StringDigestAsync(c, r, t), StringReplies.Digest);
        }

        private static List<StringKeyValue> Pairs(CommandArguments args, int start, int count)
        {
            List<StringKeyValue> entries = new List<StringKeyValue>(count);
            for (int i = 0; i < count; i++)
            {
                entries.Add(new StringKeyValue { Key = args.Key(start + i * 2), Value = args.Take(start + i * 2 + 1) });
            }
            return entries;
        }

        private static StringConditionEnum ConditionToken(CommandArguments args, int index)
        {
            if (args.Is(index, "IFEQ")) return StringConditionEnum.IfEqual;
            if (args.Is(index, "IFNE")) return StringConditionEnum.IfNotEqual;
            if (args.Is(index, "IFDEQ")) return StringConditionEnum.IfDigestEqual;
            if (args.Is(index, "IFDNE")) return StringConditionEnum.IfDigestNotEqual;
            return StringConditionEnum.Always;
        }

        private static string? DigestError(StringConditionEnum condition, byte[]? comparand)
        {
            if (condition != StringConditionEnum.IfDigestEqual && condition != StringConditionEnum.IfDigestNotEqual) return null;
            if (comparand == null || comparand.Length != 16) return DigestLength;
            return null;
        }

        private static double FloatBound(CommandArguments args, int index, string name)
        {
            double value;
            if (!TryParseLongDouble(args, index, out value)) throw new CommandException("ERR " + name + " is not a valid float");
            return value;
        }

        #endregion
    }
}
