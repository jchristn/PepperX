namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the <c>TOPK.*</c> commands with RedisBloom 8.12's arity, argument checks, and error texts.
    /// </summary>
    public static class TopKCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("TOPK.RESERVE", -3, DataTypeFamilyEnum.TopK, W, ParseReserve),
            new DataTypeCommandSpec("TOPK.ADD", -3, DataTypeFamilyEnum.TopK, W, ParseAdd),
            new DataTypeCommandSpec("TOPK.INCRBY", -4, DataTypeFamilyEnum.TopK, W, ParseIncrement),
            new DataTypeCommandSpec("TOPK.QUERY", -3, DataTypeFamilyEnum.TopK, DataTypeCommandFlagsEnum.ReadOnly, ParseQuery),
            new DataTypeCommandSpec("TOPK.COUNT", -3, DataTypeFamilyEnum.TopK, DataTypeCommandFlagsEnum.ReadOnly, ParseQuery),
            new DataTypeCommandSpec("TOPK.LIST", -2, DataTypeFamilyEnum.TopK, DataTypeCommandFlagsEnum.ReadOnly, ParseList),
            new DataTypeCommandSpec("TOPK.INFO", 2, DataTypeFamilyEnum.TopK, DataTypeCommandFlagsEnum.ReadOnly, ParseInfo)
        };

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum W = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseReserve(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count != 3 && args.Count != 6) throw SketchArgs.WrongArity(spec);
            TopKReserveRequest request = new TopKReserveRequest
            {
                Key = args.Key(1),
                Width = TopK.DefaultWidth,
                Depth = TopK.DefaultDepth,
                Decay = TopK.DefaultDecay
            };
            request.ArgumentError = ReserveError(args, request);
            return new DataTypeCommand<TopKReserveRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TopK(e).TopKReserveAsync(c, r, t), TopKReplies.Reserve);
        }

        private static string? ReserveError(CommandArguments args, TopKReserveRequest request)
        {
            long v;
            if (!SketchArgs.TryLong(args, 2, out v) || v > UInt32.MaxValue || v < 1) return "TopK: invalid k";
            request.K = (uint)v;
            if (args.Count != 6) return null;
            if (!SketchArgs.TryLong(args, 3, out v) || v > UInt32.MaxValue || v < 1) return "TopK: invalid width";
            request.Width = (uint)v;
            if (!SketchArgs.TryLong(args, 4, out v) || v > UInt32.MaxValue || v < 1) return "TopK: invalid depth";
            request.Depth = (uint)v;
            double decay;
            if (!SketchArgs.TryDouble(args, 5, out decay) || decay <= 0 || decay > 1) return "TopK: invalid decay value. must be '<= 1' & '> 0'";
            request.Decay = decay;
            return null;
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            TopKAddRequest request = new TopKAddRequest { Key = args.Key(1), Items = args.BytesList(2, args.Count - 2) };
            return Add(spec, request);
        }

        private static DataTypeCommand ParseIncrement(CommandArguments args, DataTypeCommandSpec spec)
        {
            if ((args.Count - 2) % 2 != 0) throw SketchArgs.WrongArity(spec);
            TopKAddRequest request = new TopKAddRequest { Key = args.Key(1), Increments = new List<uint>() };
            for (int i = 2; i < args.Count; i += 2)
            {
                int index = (i - 2) / 2;
                request.Items.Add(args.Bytes(i));
                if (request.IncrementErrorIndex >= 0) continue;
                long increment;
                if (!SketchArgs.TryLong(args, i + 1, out increment) || increment < 0 || increment > 100000) request.IncrementErrorIndex = index;
                else request.Increments.Add((uint)increment);
            }
            return Add(spec, request);
        }

        private static DataTypeCommand Add(DataTypeCommandSpec spec, TopKAddRequest request)
        {
            return new DataTypeCommand<TopKAddRequest, TopKItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TopK(e).TopKAddAsync(c, r, t), TopKReplies.Add);
        }

        private static DataTypeCommand ParseQuery(CommandArguments args, DataTypeCommandSpec spec)
        {
            SketchItemsRequest request = new SketchItemsRequest { Key = args.Key(1), Items = args.BytesList(2, args.Count - 2), Multi = true };
            if (spec.Name == "TOPK.COUNT")
            {
                return new DataTypeCommand<SketchItemsRequest, SketchItemsResult>(spec, request,
                    (e, c, r, t) => ProbabilisticEngines.TopK(e).TopKCountAsync(c, r, t), TopKReplies.Count);
            }
            return new DataTypeCommand<SketchItemsRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TopK(e).TopKQueryAsync(c, r, t), TopKReplies.Query);
        }

        private static DataTypeCommand ParseList(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count != 2 && args.Count != 3) throw SketchArgs.WrongArity(spec);
            bool withCount = false;
            if (args.Count == 3)
            {
                if (!IsPrefixOf(args.Span(2), "WITHCOUNT")) throw new CommandException("WITHCOUNT keyword expected");
                withCount = true;
            }
            TopKListRequest request = new TopKListRequest { Key = args.Key(1), WithCount = withCount };
            return new DataTypeCommand<TopKListRequest, TopKListResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TopK(e).TopKListAsync(c, r, t), TopKReplies.List);
        }

        private static bool IsPrefixOf(ReadOnlySpan<byte> s, string token)
        {
            // strncasecmp(arg, token, strlen(arg)): the argument, up to its first NUL, must be a prefix.
            for (int i = 0; i < s.Length; i++)
            {
                int a = s[i];
                if (a == 0) return true;
                if (i >= token.Length) return false;
                if (a >= 'a' && a <= 'z') a -= 32;
                if (a != token[i]) return false;
            }
            return true;
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, SketchInfoResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TopK(e).TopKInfoAsync(c, r, t), TopKReplies.Info);
        }

        #endregion
    }
}
