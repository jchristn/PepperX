namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the sorted-set commands (<c>ZADD</c> through <c>ZMOVEMEMBER</c>, and the blocking <c>BZPOPMIN</c>,
    /// <c>BZPOPMAX</c>, <c>BZMPOP</c>, <c>BZMOVE</c>) into requests, with Redis's argument errors in Redis's
    /// order. Arity is checked by <see cref="DataTypeCommandParser"/> before these run. Errors Redis raises only
    /// after looking at the stored value (<c>WRONGTYPE</c>, and options Redis skips for a missing key) are the
    /// engine's.
    /// </summary>
    public static class SortedSetCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("ZADD", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseAdd),
            new DataTypeCommandSpec("ZINCRBY", 4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseIncrementBy),
            new DataTypeCommandSpec("ZREM", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseRemove),
            new DataTypeCommandSpec("ZCARD", 2, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseCardinality),
            new DataTypeCommandSpec("ZSCORE", 3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseScore),
            new DataTypeCommandSpec("ZMSCORE", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseMultiScore),
            new DataTypeCommandSpec("ZRANK", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseRank),
            new DataTypeCommandSpec("ZREVRANK", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseRank),
            new DataTypeCommandSpec("ZCOUNT", 4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseCount),
            new DataTypeCommandSpec("ZLEXCOUNT", 4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseLexCount),
            new DataTypeCommandSpec("ZRANGE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRange),
            new DataTypeCommandSpec("ZRANGESTORE", -5, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseRangeStore),
            new DataTypeCommandSpec("ZREVRANGE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRange),
            new DataTypeCommandSpec("ZRANGEBYSCORE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRange),
            new DataTypeCommandSpec("ZREVRANGEBYSCORE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRange),
            new DataTypeCommandSpec("ZRANGEBYLEX", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRange),
            new DataTypeCommandSpec("ZREVRANGEBYLEX", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRange),
            new DataTypeCommandSpec("ZREMRANGEBYRANK", 4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write, ParseRemoveRange),
            new DataTypeCommandSpec("ZREMRANGEBYSCORE", 4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write, ParseRemoveRange),
            new DataTypeCommandSpec("ZREMRANGEBYLEX", 4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write, ParseRemoveRange),
            new DataTypeCommandSpec("ZPOPMIN", -2, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParsePop),
            new DataTypeCommandSpec("ZPOPMAX", -2, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParsePop),
            new DataTypeCommandSpec("ZMPOP", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.MovableKeys, ParseMultiPop),
            new DataTypeCommandSpec("ZRANDMEMBER", -2, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRandomMember),
            new DataTypeCommandSpec("ZUNION", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys, ParseCombine),
            new DataTypeCommandSpec("ZINTER", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys, ParseCombine),
            new DataTypeCommandSpec("ZDIFF", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys, ParseCombine),
            new DataTypeCommandSpec("ZUNIONSTORE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.MovableKeys, ParseCombineStore),
            new DataTypeCommandSpec("ZINTERSTORE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.MovableKeys, ParseCombineStore),
            new DataTypeCommandSpec("ZDIFFSTORE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.MovableKeys, ParseCombineStore),
            new DataTypeCommandSpec("ZINTERCARD", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys, ParseIntersectCardinality),
            new DataTypeCommandSpec("ZSCAN", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.ReadOnly, ParseScan),
            new DataTypeCommandSpec("ZMOVE", -4, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseMove),
            new DataTypeCommandSpec("ZMOVEMEMBER", -6, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseMoveMembers),
            new DataTypeCommandSpec("BZPOPMIN", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Blocking | DataTypeCommandFlagsEnum.Fast, ParseBlockingPop),
            new DataTypeCommandSpec("BZPOPMAX", -3, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Blocking | DataTypeCommandFlagsEnum.Fast, ParseBlockingPop),
            new DataTypeCommandSpec("BZMPOP", -5, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Blocking | DataTypeCommandFlagsEnum.MovableKeys, ParseMultiPop),
            new DataTypeCommandSpec("BZMOVE", -5, DataTypeFamilyEnum.SortedSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Blocking, ParseMove)
        };

        #endregion

        #region Private-Members

        private static string NxXxIncompatible => "ERR XX and NX options at the same time are not compatible";

        private static string GtLtNxIncompatible => "ERR GT, LT, and/or NX options at the same time are not compatible";

        private static string IncrSinglePair => "ERR INCR option supports a single increment-element pair";

        private static string LimitNeedsBy => "ERR syntax error, LIMIT is only supported in combination with either BYSCORE or BYLEX";

        private static string WithScoresWithLex => "ERR syntax error, WITHSCORES not supported in combination with BYLEX";

        private static string CountNotPositive => "ERR count should be greater than 0";

        private static string RandomCountOutOfRange => "ERR value is out of range, value must between -9223372036854775807 and 9223372036854775807";

        private static string RandomCountWithScoresOutOfRange => "ERR value is out of range";

        private static string WeightNotFloat => "ERR weight value is not a float";

        private static string LimitNegative => "ERR LIMIT can't be negative";

        private static string NoValuesOnlyHscan => "ERR NOVALUES option can only be used in HSCAN";

        private static string NumMembersNotPositive => "ERR Number of members must be a positive integer";

        private static string NumMembersMismatch => "ERR The `num-members` parameter must match the number of arguments";

        #endregion

        #region Private-Methods

        private static string AtLeastOneKey(string command)
        {
            return "ERR at least 1 input key is needed for '" + command.ToLowerInvariant() + "' command";
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetAddRequest request = new SortedSetAddRequest { Key = args.Key(1) };
            int scoreIndex = 2;
            while (scoreIndex < args.Count)
            {
                if (args.Is(scoreIndex, "NX")) request.OnlyIfNew = true;
                else if (args.Is(scoreIndex, "XX")) request.OnlyIfExists = true;
                else if (args.Is(scoreIndex, "CH")) request.ReturnChanged = true;
                else if (args.Is(scoreIndex, "INCR")) request.Increment = true;
                else if (args.Is(scoreIndex, "GT")) request.OnlyIfGreater = true;
                else if (args.Is(scoreIndex, "LT")) request.OnlyIfLess = true;
                else break;
                scoreIndex++;
            }
            int elements = args.Count - scoreIndex;
            if (elements == 0 || elements % 2 != 0) throw new CommandException(RedisErrors.Syntax);
            elements /= 2;
            if (request.OnlyIfNew && request.OnlyIfExists) throw new CommandException(NxXxIncompatible);
            if ((request.OnlyIfGreater && request.OnlyIfNew) || (request.OnlyIfLess && request.OnlyIfNew) || (request.OnlyIfGreater && request.OnlyIfLess))
            {
                throw new CommandException(GtLtNxIncompatible);
            }
            if (request.Increment && elements > 1) throw new CommandException(IncrSinglePair);
            List<double> scores = new List<double>(elements);
            for (int j = 0; j < elements; j++) scores.Add(args.Double(scoreIndex + j * 2));
            for (int j = 0; j < elements; j++) request.Entries.Add(new SortedSetEntry(args.Bytes(scoreIndex + j * 2 + 1), scores[j]));
            return AddCommand(spec, request);
        }

        private static DataTypeCommand ParseIncrementBy(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetAddRequest request = new SortedSetAddRequest
            {
                Key = args.Key(1),
                Increment = true
            };
            request.Entries.Add(new SortedSetEntry(args.Bytes(3), args.Double(2)));
            return AddCommand(spec, request);
        }

        private static DataTypeCommand AddCommand(DataTypeCommandSpec spec, SortedSetAddRequest request)
        {
            return new DataTypeCommand<SortedSetAddRequest, SortedSetAddResult>(spec, request,
                (e, c, r, t) => e.SortedSetAddAsync(c, r, t), SortedSetReplies.Add);
        }

        private static DataTypeCommand ParseRemove(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetMembersRequest request = new SortedSetMembersRequest
            {
                Key = args.Key(1),
                Members = args.BytesList(2, args.Count - 2)
            };
            return new DataTypeCommand<SortedSetMembersRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetRemoveAsync(c, r, t), SortedSetReplies.Count);
        }

        private static DataTypeCommand ParseCardinality(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetCardinalityAsync(c, r, t), SortedSetReplies.Count);
        }

        private static DataTypeCommand ParseScore(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetMembersRequest request = new SortedSetMembersRequest
            {
                Key = args.Key(1),
                Members = args.BytesList(2, 1)
            };
            return new DataTypeCommand<SortedSetMembersRequest, SortedSetScoresResult>(spec, request,
                (e, c, r, t) => e.SortedSetScoreAsync(c, r, t), SortedSetReplies.Score);
        }

        private static DataTypeCommand ParseMultiScore(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetMembersRequest request = new SortedSetMembersRequest
            {
                Key = args.Key(1),
                Members = args.BytesList(2, args.Count - 2)
            };
            return new DataTypeCommand<SortedSetMembersRequest, SortedSetScoresResult>(spec, request,
                (e, c, r, t) => e.SortedSetScoreAsync(c, r, t), SortedSetReplies.MultiScore);
        }

        private static DataTypeCommand ParseRank(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 4) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            SortedSetRankRequest request = new SortedSetRankRequest
            {
                Key = args.Key(1),
                Member = args.Bytes(2),
                Reverse = spec.Name == "ZREVRANK"
            };
            if (args.Count == 4)
            {
                if (!args.Is(3, "WITHSCORE")) throw new CommandException(RedisErrors.Syntax);
                request.WithScore = true;
            }
            return new DataTypeCommand<SortedSetRankRequest, SortedSetRankResult>(spec, request,
                (e, c, r, t) => e.SortedSetRankAsync(c, r, t), SortedSetReplies.Rank);
        }

        private static DataTypeCommand ParseCount(CommandArguments args, DataTypeCommandSpec spec)
        {
            ScoreBound min;
            ScoreBound max;
            ParseScoreRange(args, 2, 3, out min, out max);
            SortedSetCountRequest request = new SortedSetCountRequest
            {
                Key = args.Key(1),
                Min = min,
                Max = max
            };
            return new DataTypeCommand<SortedSetCountRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetCountAsync(c, r, t), SortedSetReplies.Count);
        }

        private static DataTypeCommand ParseLexCount(CommandArguments args, DataTypeCommandSpec spec)
        {
            LexBound min;
            LexBound max;
            ParseLexRange(args, 2, 3, out min, out max);
            SortedSetLexCountRequest request = new SortedSetLexCountRequest
            {
                Key = args.Key(1),
                Min = min,
                Max = max
            };
            return new DataTypeCommand<SortedSetLexCountRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetLexCountAsync(c, r, t), SortedSetReplies.Count);
        }

        private static void ParseScoreRange(CommandArguments args, int minIndex, int maxIndex, out ScoreBound min, out ScoreBound max)
        {
            if (!ScoreBound.TryParse(args.Span(minIndex), out min) || !ScoreBound.TryParse(args.Span(maxIndex), out max))
            {
                throw new CommandException(RedisErrors.MinMaxNotFloat);
            }
        }

        private static void ParseLexRange(CommandArguments args, int minIndex, int maxIndex, out LexBound min, out LexBound max)
        {
            LexBound? lo;
            LexBound? hi;
            if (!LexBound.TryParse(args.Span(minIndex), out lo) || lo == null || !LexBound.TryParse(args.Span(maxIndex), out hi) || hi == null)
            {
                throw new CommandException(RedisErrors.MinMaxNotLexRange);
            }
            min = lo;
            max = hi;
        }

        private static DataTypeCommand ParseRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetRangeKindEnum? kind = null;
            bool? reverse = null;
            switch (spec.Name)
            {
                case "ZREVRANGE": kind = SortedSetRangeKindEnum.Rank; reverse = true; break;
                case "ZRANGEBYSCORE": kind = SortedSetRangeKindEnum.Score; reverse = false; break;
                case "ZREVRANGEBYSCORE": kind = SortedSetRangeKindEnum.Score; reverse = true; break;
                case "ZRANGEBYLEX": kind = SortedSetRangeKindEnum.Lex; reverse = false; break;
                case "ZREVRANGEBYLEX": kind = SortedSetRangeKindEnum.Lex; reverse = true; break;
                default: break;
            }
            bool withScores;
            SortedSetRangeQuery query = ParseRangeQuery(args, 1, false, kind, reverse, out withScores);
            SortedSetRangeRequest request = new SortedSetRangeRequest
            {
                Key = args.Key(1),
                Query = query,
                WithScores = withScores
            };
            return new DataTypeCommand<SortedSetRangeRequest, SortedSetEntriesResult>(spec, request,
                (e, c, r, t) => e.SortedSetRangeAsync(c, r, t), SortedSetReplies.Range);
        }

        private static DataTypeCommand ParseRangeStore(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool withScores;
            SortedSetRangeQuery query = ParseRangeQuery(args, 2, true, null, null, out withScores);
            SortedSetRangeStoreRequest request = new SortedSetRangeStoreRequest
            {
                Destination = args.Key(1),
                Source = args.Key(2),
                Query = query
            };
            return new DataTypeCommand<SortedSetRangeStoreRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetRangeStoreAsync(c, r, t), SortedSetReplies.Count);
        }

        /// <summary>
        /// Redis <c>zrangeGenericCommand</c>: options first, then the conflicting-option checks, then the range.
        /// A fixed kind or direction (the legacy commands) makes the matching token a syntax error, as in Redis.
        /// </summary>
        private static SortedSetRangeQuery ParseRangeQuery(CommandArguments args, int keyIndex, bool store, SortedSetRangeKindEnum? fixedKind, bool? fixedReverse, out bool withScores)
        {
            withScores = false;
            SortedSetRangeKindEnum? kind = fixedKind;
            bool? reverse = fixedReverse;
            long offset = 0;
            long limit = -1;
            for (int j = keyIndex + 3; j < args.Count; j++)
            {
                int left = args.Count - j - 1;
                if (!store && args.Is(j, "WITHSCORES"))
                {
                    withScores = true;
                }
                else if (args.Is(j, "LIMIT") && left >= 2)
                {
                    offset = args.Long(j + 1);
                    limit = args.Long(j + 2);
                    j += 2;
                }
                else if (reverse == null && args.Is(j, "REV"))
                {
                    reverse = true;
                }
                else if (kind == null && args.Is(j, "BYLEX"))
                {
                    kind = SortedSetRangeKindEnum.Lex;
                }
                else if (kind == null && args.Is(j, "BYSCORE"))
                {
                    kind = SortedSetRangeKindEnum.Score;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            SortedSetRangeKindEnum k = kind ?? SortedSetRangeKindEnum.Rank;
            bool rev = reverse ?? false;
            if (limit != -1 && k == SortedSetRangeKindEnum.Rank) throw new CommandException(LimitNeedsBy);
            if (withScores && k == SortedSetRangeKindEnum.Lex) throw new CommandException(WithScoresWithLex);
            int minIndex = keyIndex + 1;
            int maxIndex = keyIndex + 2;
            if (rev && k != SortedSetRangeKindEnum.Rank)
            {
                minIndex = keyIndex + 2;
                maxIndex = keyIndex + 1;
            }
            SortedSetRangeQuery query = new SortedSetRangeQuery
            {
                Kind = k,
                Reverse = rev,
                Offset = offset,
                Count = limit
            };
            if (k == SortedSetRangeKindEnum.Rank)
            {
                query.Offset = 0;
                query.Start = args.Long(minIndex);
                query.Stop = args.Long(maxIndex);
            }
            else if (k == SortedSetRangeKindEnum.Score)
            {
                ScoreBound min;
                ScoreBound max;
                ParseScoreRange(args, minIndex, maxIndex, out min, out max);
                query.MinScore = min;
                query.MaxScore = max;
            }
            else
            {
                LexBound min;
                LexBound max;
                ParseLexRange(args, minIndex, maxIndex, out min, out max);
                query.MinLex = min;
                query.MaxLex = max;
            }
            return query;
        }

        private static DataTypeCommand ParseRemoveRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetRangeQuery query = new SortedSetRangeQuery();
            if (spec.Name == "ZREMRANGEBYRANK")
            {
                query.Kind = SortedSetRangeKindEnum.Rank;
                query.Start = args.Long(2);
                query.Stop = args.Long(3);
            }
            else if (spec.Name == "ZREMRANGEBYSCORE")
            {
                ScoreBound min;
                ScoreBound max;
                ParseScoreRange(args, 2, 3, out min, out max);
                query.Kind = SortedSetRangeKindEnum.Score;
                query.MinScore = min;
                query.MaxScore = max;
            }
            else
            {
                LexBound min;
                LexBound max;
                ParseLexRange(args, 2, 3, out min, out max);
                query.Kind = SortedSetRangeKindEnum.Lex;
                query.MinLex = min;
                query.MaxLex = max;
            }
            SortedSetRemoveRangeRequest request = new SortedSetRemoveRangeRequest
            {
                Key = args.Key(1),
                Query = query
            };
            return new DataTypeCommand<SortedSetRemoveRangeRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetRemoveRangeAsync(c, r, t), SortedSetReplies.Count);
        }

        private static DataTypeCommand ParsePop(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw new CommandException(RedisErrors.Syntax);
            SortedSetPopRequest request = new SortedSetPopRequest
            {
                Key = args.Key(1),
                End = spec.Name == "ZPOPMAX" ? SortedSetEndEnum.Max : SortedSetEndEnum.Min
            };
            if (args.Count == 3) request.Count = args.LongInRange(2, 0, Int64.MaxValue, RedisErrors.OutOfRangePositive);
            return new DataTypeCommand<SortedSetPopRequest, SortedSetEntriesResult>(spec, request,
                (e, c, r, t) => e.SortedSetPopAsync(c, r, t), SortedSetReplies.Pop);
        }

        private static DataTypeCommand ParseBlockingPop(CommandArguments args, DataTypeCommandSpec spec)
        {
            double timeout = DataTypeCommandParser.ParseTimeoutSeconds(args, args.Count - 1);
            SortedSetMultiPopRequest request = new SortedSetMultiPopRequest
            {
                Keys = args.Keys(1, args.Count - 2),
                End = spec.Name == "BZPOPMAX" ? SortedSetEndEnum.Max : SortedSetEndEnum.Min,
                Count = 1
            };
            DataTypeCommand command = new DataTypeCommand<SortedSetMultiPopRequest, SortedSetMultiPopResult>(spec, request,
                (e, c, r, t) => e.SortedSetMultiPopAsync(c, r, t), SortedSetReplies.BlockingPop);
            command.BlockTimeoutSeconds = timeout;
            return command;
        }

        /// <summary>
        /// <c>ZMPOP numkeys key... MIN|MAX [COUNT n]</c> and <c>BZMPOP timeout numkeys ...</c> (Redis
        /// <c>zmpopGenericCommand</c>, which parses the <c>BZMPOP</c> timeout last).
        /// </summary>
        private static DataTypeCommand ParseMultiPop(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool blocking = spec.Name == "BZMPOP";
            int numKeysIndex = blocking ? 2 : 1;
            long numKeys = args.LongInRange(numKeysIndex, 1, Int64.MaxValue, RedisErrors.NumKeysNotPositive);
            if (numKeys >= args.Count - numKeysIndex - 1) throw new CommandException(RedisErrors.Syntax);
            int whereIndex = numKeysIndex + (int)numKeys + 1;
            SortedSetMultiPopRequest request = new SortedSetMultiPopRequest { Keys = args.Keys(numKeysIndex + 1, (int)numKeys) };
            if (args.Is(whereIndex, "MIN")) request.End = SortedSetEndEnum.Min;
            else if (args.Is(whereIndex, "MAX")) request.End = SortedSetEndEnum.Max;
            else throw new CommandException(RedisErrors.Syntax);
            bool countGiven = false;
            for (int j = whereIndex + 1; j < args.Count; j++)
            {
                int remaining = args.Count - j - 1;
                if (!countGiven && args.Is(j, "COUNT") && remaining > 0)
                {
                    request.Count = args.LongInRange(j + 1, 1, Int64.MaxValue, CountNotPositive);
                    countGiven = true;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            DataTypeCommand command = new DataTypeCommand<SortedSetMultiPopRequest, SortedSetMultiPopResult>(spec, request,
                (e, c, r, t) => e.SortedSetMultiPopAsync(c, r, t), SortedSetReplies.MultiPop);
            if (blocking) command.BlockTimeoutSeconds = DataTypeCommandParser.ParseTimeoutSeconds(args, 1);
            return command;
        }

        private static DataTypeCommand ParseRandomMember(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetRandomMemberRequest request = new SortedSetRandomMemberRequest { Key = args.Key(1) };
            if (args.Count >= 3)
            {
                long count = args.Long(2);
                if (count < -Int64.MaxValue) throw new CommandException(RandomCountOutOfRange);
                if (args.Count > 4 || (args.Count == 4 && !args.Is(3, "WITHSCORES"))) throw new CommandException(RedisErrors.Syntax);
                if (args.Count == 4)
                {
                    request.WithScores = true;
                    if (count < -(Int64.MaxValue / 2) || count > Int64.MaxValue / 2) throw new CommandException(RandomCountWithScoresOutOfRange);
                }
                request.Count = count;
            }
            return new DataTypeCommand<SortedSetRandomMemberRequest, SortedSetEntriesResult>(spec, request,
                (e, c, r, t) => e.SortedSetRandomMemberAsync(c, r, t), SortedSetReplies.RandomMember);
        }

        private static SetOperationEnum OperationOf(string name)
        {
            if (name.StartsWith("ZUNION", StringComparison.Ordinal)) return SetOperationEnum.Union;
            if (name.StartsWith("ZINTER", StringComparison.Ordinal)) return SetOperationEnum.Intersect;
            return SetOperationEnum.Difference;
        }

        /// <summary>
        /// Redis <c>zunionInterDiffGenericCommand</c>: numkeys, keys, then <c>WEIGHTS</c>, <c>AGGREGATE</c>, and
        /// (non-store) <c>WITHSCORES</c>; <c>ZDIFF</c> takes neither weights nor an aggregate; <c>ZINTERCARD</c>
        /// takes only <c>LIMIT</c>.
        /// </summary>
        private static List<string> ParseCombineArguments(CommandArguments args, DataTypeCommandSpec spec, int numKeysIndex, bool store, bool cardinalityOnly,
            SetOperationEnum operation, List<double> weights, out SortedSetAggregateEnum aggregate, out bool withScores, out long limit)
        {
            aggregate = SortedSetAggregateEnum.Sum;
            withScores = false;
            limit = 0;
            long setCount = args.Long(numKeysIndex);
            if (setCount < 1) throw new CommandException(AtLeastOneKey(spec.Name));
            if (setCount > args.Count - (numKeysIndex + 1)) throw new CommandException(RedisErrors.Syntax);
            int n = (int)setCount;
            List<string> keys = args.Keys(numKeysIndex + 1, n);
            int j = numKeysIndex + 1 + n;
            int remaining = args.Count - j;
            while (remaining > 0)
            {
                if (operation != SetOperationEnum.Difference && !cardinalityOnly && remaining >= n + 1 && args.Is(j, "WEIGHTS"))
                {
                    j++;
                    remaining--;
                    weights.Clear();
                    for (int i = 0; i < n; i++, j++, remaining--) weights.Add(args.Double(j, WeightNotFloat));
                }
                else if (operation != SetOperationEnum.Difference && !cardinalityOnly && remaining >= 2 && args.Is(j, "AGGREGATE"))
                {
                    j++;
                    remaining--;
                    if (args.Is(j, "SUM")) aggregate = SortedSetAggregateEnum.Sum;
                    else if (args.Is(j, "MIN")) aggregate = SortedSetAggregateEnum.Min;
                    else if (args.Is(j, "MAX")) aggregate = SortedSetAggregateEnum.Max;
                    else if (args.Is(j, "COUNT")) aggregate = SortedSetAggregateEnum.Count;
                    else throw new CommandException(RedisErrors.Syntax);
                    j++;
                    remaining--;
                }
                else if (cardinalityOnly && remaining >= 2 && args.Is(j, "LIMIT"))
                {
                    limit = args.LongInRange(j + 1, 0, Int64.MaxValue, LimitNegative);
                    j += 2;
                    remaining -= 2;
                }
                else if (!store && !cardinalityOnly && remaining >= 1 && args.Is(j, "WITHSCORES"))
                {
                    j++;
                    remaining--;
                    withScores = true;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return keys;
        }

        private static DataTypeCommand ParseCombine(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetOperationEnum operation = OperationOf(spec.Name);
            List<double> weights = new List<double>();
            SortedSetAggregateEnum aggregate;
            bool withScores;
            long limit;
            List<string> keys = ParseCombineArguments(args, spec, 1, false, false, operation, weights, out aggregate, out withScores, out limit);
            SortedSetCombineRequest request = new SortedSetCombineRequest
            {
                Operation = operation,
                Keys = keys,
                Weights = weights,
                Aggregate = aggregate,
                WithScores = withScores
            };
            return new DataTypeCommand<SortedSetCombineRequest, SortedSetEntriesResult>(spec, request,
                (e, c, r, t) => e.SortedSetCombineAsync(c, r, t), SortedSetReplies.Combine);
        }

        private static DataTypeCommand ParseCombineStore(CommandArguments args, DataTypeCommandSpec spec)
        {
            SetOperationEnum operation = OperationOf(spec.Name);
            List<double> weights = new List<double>();
            SortedSetAggregateEnum aggregate;
            bool withScores;
            long limit;
            List<string> keys = ParseCombineArguments(args, spec, 2, true, false, operation, weights, out aggregate, out withScores, out limit);
            SortedSetCombineStoreRequest request = new SortedSetCombineStoreRequest
            {
                Operation = operation,
                Destination = args.Key(1),
                Keys = keys,
                Weights = weights,
                Aggregate = aggregate
            };
            return new DataTypeCommand<SortedSetCombineStoreRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetCombineStoreAsync(c, r, t), SortedSetReplies.Count);
        }

        private static DataTypeCommand ParseIntersectCardinality(CommandArguments args, DataTypeCommandSpec spec)
        {
            List<double> weights = new List<double>();
            SortedSetAggregateEnum aggregate;
            bool withScores;
            long limit;
            List<string> keys = ParseCombineArguments(args, spec, 1, false, true, SetOperationEnum.Intersect, weights, out aggregate, out withScores, out limit);
            SortedSetIntersectCardinalityRequest request = new SortedSetIntersectCardinalityRequest
            {
                Keys = keys,
                Limit = limit
            };
            return new DataTypeCommand<SortedSetIntersectCardinalityRequest, CountResult>(spec, request,
                (e, c, r, t) => e.SortedSetIntersectCardinalityAsync(c, r, t), SortedSetReplies.Count);
        }

        private static DataTypeCommand ParseScan(CommandArguments args, DataTypeCommandSpec spec)
        {
            MemberScanRequest request = new MemberScanRequest
            {
                Key = args.Key(1),
                Cursor = args.Cursor(2)
            };
            int i = 3;
            while (i < args.Count)
            {
                int left = args.Count - i;
                if (args.Is(i, "COUNT") && left >= 2)
                {
                    long count = args.Long(i + 1);
                    if (count < 1) throw new CommandException(RedisErrors.Syntax);
                    request.Count = count;
                    i += 2;
                }
                else if (args.Is(i, "MATCH") && left >= 2)
                {
                    byte[] pattern = args.Bytes(i + 1);
                    request.Pattern = pattern.Length == 1 && pattern[0] == (byte)'*' ? null : pattern;
                    i += 2;
                }
                else if (args.Is(i, "NOVALUES"))
                {
                    throw new CommandException(NoValuesOnlyHscan);
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<MemberScanRequest, SortedSetScanResult>(spec, request,
                (e, c, r, t) => e.SortedSetScanAsync(c, r, t), SortedSetReplies.Scan);
        }

        /// <summary>
        /// <c>ZMOVE source destination MIN|MAX|BYSCORE min max [COUNT n]</c> and
        /// <c>BZMOVE source destination MIN|MAX timeout [COUNT n]</c>.
        /// </summary>
        private static DataTypeCommand ParseMove(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool blocking = spec.Name == "BZMOVE";
            SortedSetMoveRequest request = new SortedSetMoveRequest
            {
                Source = args.Key(1),
                Destination = args.Key(2)
            };
            int j = 3;
            if (args.Is(j, "MIN"))
            {
                request.Selection = SortedSetMoveSelectionEnum.Min;
                j++;
            }
            else if (args.Is(j, "MAX"))
            {
                request.Selection = SortedSetMoveSelectionEnum.Max;
                j++;
            }
            else if (!blocking && args.Is(j, "BYSCORE"))
            {
                if (args.Count < j + 3) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
                ScoreBound min;
                ScoreBound max;
                ParseScoreRange(args, j + 1, j + 2, out min, out max);
                request.Selection = SortedSetMoveSelectionEnum.Score;
                request.MinScore = min;
                request.MaxScore = max;
                j += 3;
            }
            else
            {
                throw new CommandException(RedisErrors.Syntax);
            }
            double timeout = 0;
            if (blocking)
            {
                timeout = DataTypeCommandParser.ParseTimeoutSeconds(args, j);
                j++;
            }
            bool countGiven = false;
            for (; j < args.Count; j++)
            {
                if (!countGiven && args.Is(j, "COUNT") && j + 1 < args.Count)
                {
                    request.Count = args.LongInRange(j + 1, 1, Int64.MaxValue, CountNotPositive);
                    countGiven = true;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            // BYSCORE without COUNT moves every member in the range (Redis 8.12.1); MIN and MAX move one.
            if (!countGiven && request.Selection == SortedSetMoveSelectionEnum.Score) request.Count = Int64.MaxValue;
            DataTypeCommand command = new DataTypeCommand<SortedSetMoveRequest, SortedSetEntriesResult>(spec, request,
                (e, c, r, t) => e.SortedSetMoveAsync(c, r, t), SortedSetReplies.Move);
            // Nothing can move from a key to itself, so Redis does not wait for it.
            if (blocking && request.Source != request.Destination) command.BlockTimeoutSeconds = timeout;
            return command;
        }

        /// <summary>
        /// <c>ZMOVEMEMBER source destination [NX|XX] MEMBERS num member...</c>; the options may come in any order,
        /// each once.
        /// </summary>
        private static DataTypeCommand ParseMoveMembers(CommandArguments args, DataTypeCommandSpec spec)
        {
            SortedSetMoveMembersRequest request = new SortedSetMoveMembersRequest
            {
                Source = args.Key(1),
                Destination = args.Key(2)
            };
            bool nx = false;
            bool xx = false;
            bool membersGiven = false;
            int j = 3;
            while (j < args.Count)
            {
                if (!nx && args.Is(j, "NX"))
                {
                    nx = true;
                    j++;
                }
                else if (!xx && args.Is(j, "XX"))
                {
                    xx = true;
                    j++;
                }
                else if (!membersGiven && args.Is(j, "MEMBERS") && j + 1 < args.Count)
                {
                    long num = args.LongInRange(j + 1, 1, Int64.MaxValue, NumMembersNotPositive);
                    if (num > args.Count - j - 2) throw new CommandException(NumMembersMismatch);
                    request.Members = args.BytesList(j + 2, (int)num);
                    membersGiven = true;
                    j += 2 + (int)num;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            if (!membersGiven) throw new CommandException(RedisErrors.Syntax);
            if (nx && xx) throw new CommandException(NxXxIncompatible);
            request.Condition = nx ? MemberPresenceConditionEnum.IfAbsent : xx ? MemberPresenceConditionEnum.IfPresent : MemberPresenceConditionEnum.Always;
            return new DataTypeCommand<SortedSetMoveMembersRequest, SortedSetEntriesResult>(spec, request,
                (e, c, r, t) => e.SortedSetMoveMembersAsync(c, r, t), SortedSetReplies.Move);
        }

        #endregion
    }
}
