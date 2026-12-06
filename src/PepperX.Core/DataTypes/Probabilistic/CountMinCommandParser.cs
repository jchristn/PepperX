namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the <c>CMS.*</c> commands with RedisBloom 8.12's arity, argument checks, and error texts.
    /// </summary>
    public static class CountMinCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("CMS.INITBYDIM", -4, DataTypeFamilyEnum.CountMin, W, ParseInit),
            new DataTypeCommandSpec("CMS.INITBYPROB", -4, DataTypeFamilyEnum.CountMin, W, ParseInit),
            new DataTypeCommandSpec("CMS.INCRBY", -4, DataTypeFamilyEnum.CountMin, W, ParseIncrement),
            new DataTypeCommandSpec("CMS.QUERY", -3, DataTypeFamilyEnum.CountMin, DataTypeCommandFlagsEnum.ReadOnly, ParseQuery),
            new DataTypeCommandSpec("CMS.MERGE", -4, DataTypeFamilyEnum.CountMin, W | DataTypeCommandFlagsEnum.MovableKeys, ParseMerge),
            new DataTypeCommandSpec("CMS.INFO", 2, DataTypeFamilyEnum.CountMin, DataTypeCommandFlagsEnum.ReadOnly, ParseInfo)
        };

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum W = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseInit(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count != 4 && args.Count != 6) throw SketchArgs.WrongArity(spec);
            CountMinInitRequest request = new CountMinInitRequest { Key = args.Key(1), CellSize = CountMinSketch.DefaultCellSize, Command = spec.Name.ToLowerInvariant() };
            request.ArgumentError = InitError(args, spec, request);
            return new DataTypeCommand<CountMinInitRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.CountMin(e).CountMinInitAsync(c, r, t), CountMinReplies.Init);
        }

        private static string? InitError(CommandArguments args, DataTypeCommandSpec spec, CountMinInitRequest request)
        {
            long width;
            long depth;
            if (spec.Name == "CMS.INITBYDIM")
            {
                if (!SketchArgs.TryLong(args, 2, out width) || width < 1) return "CMS: invalid width";
                if (!SketchArgs.TryLong(args, 3, out depth) || depth < 1) return "CMS: invalid depth";
            }
            else
            {
                double overEst;
                double prob;
                if (!SketchArgs.TryDouble(args, 2, out overEst) || overEst <= 0 || overEst >= 1) return "CMS: invalid overestimation value";
                if (!SketchArgs.TryDouble(args, 3, out prob) || prob <= 0 || prob >= 1) return "CMS: invalid prob value";
                ulong w;
                ulong d;
                CountMinSketch.DimensionsFromProbability(overEst, prob, out w, out d);
                width = unchecked((long)w);
                depth = unchecked((long)d);
            }
            if (width < 1 || depth < 1 || width > Int64.MaxValue / depth) return "CMS: invalid init arguments";
            request.Width = (ulong)width;
            request.Depth = (ulong)depth;
            if (args.Count == 4) return null;
            if (!args.Is(4, "CELL_SIZE")) return "CMS: unknown argument";
            long cellSize;
            if (!SketchArgs.TryLong(args, 5, out cellSize) || !CountMinSketch.IsValidCellSize(cellSize)) return "CMS: CELL_SIZE must be 1, 2, 4 or 8";
            request.CellSize = (byte)cellSize;
            return null;
        }

        private static DataTypeCommand ParseIncrement(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count % 2 == 1) throw SketchArgs.WrongArity(spec);
            CountMinIncrementRequest request = new CountMinIncrementRequest { Key = args.Key(1) };
            for (int i = 2; i < args.Count; i += 2)
            {
                long value;
                if (!SketchArgs.TryLong(args, i + 1, out value))
                {
                    request.ArgumentError = "CMS: Cannot parse number";
                    break;
                }
                if (value == Int64.MinValue)
                {
                    request.ArgumentError = "CMS: invalid increment";
                    break;
                }
                request.Items.Add(args.Bytes(i));
                request.Increments.Add(value);
            }
            return new DataTypeCommand<CountMinIncrementRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.CountMin(e).CountMinIncrementAsync(c, r, t), CountMinReplies.IncrementBy);
        }

        private static DataTypeCommand ParseQuery(CommandArguments args, DataTypeCommandSpec spec)
        {
            SketchItemsRequest request = new SketchItemsRequest { Key = args.Key(1), Items = args.BytesList(2, args.Count - 2), Multi = true };
            return new DataTypeCommand<SketchItemsRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.CountMin(e).CountMinQueryAsync(c, r, t), CountMinReplies.Query);
        }

        private static DataTypeCommand ParseMerge(CommandArguments args, DataTypeCommandSpec spec)
        {
            CountMinMergeRequest request = new CountMinMergeRequest { Destination = args.Key(1) };
            request.ArgumentError = MergeError(args, request);
            return new DataTypeCommand<CountMinMergeRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.CountMin(e).CountMinMergeAsync(c, r, t), CountMinReplies.Merge);
        }

        private static string? MergeError(CommandArguments args, CountMinMergeRequest request)
        {
            long numKeys;
            if (!SketchArgs.TryLong(args, 2, out numKeys)) return "CMS: invalid numkeys";
            if (numKeys <= 0) return "CMS: Number of keys must be positive";
            int remaining = args.Count - 3;
            int pos = SketchArgs.ArgIndex(args, "WEIGHTS", 3);
            if (pos >= 0) pos -= 3;
            if (pos < 0)
            {
                if (numKeys != remaining) return "CMS: wrong number of keys";
            }
            else if (pos != numKeys || remaining != 1 + numKeys * 2)
            {
                return "CMS: wrong number of keys/weights";
            }
            int n = (int)numKeys;
            for (int i = 0; i < n; i++)
            {
                request.Sources.Add(args.Key(3 + i));
                if (pos < 0)
                {
                    request.Weights.Add(1);
                    continue;
                }
                if (request.WeightErrorIndex >= 0) continue;
                long weight;
                if (!SketchArgs.TryLong(args, 3 + n + 1 + i, out weight)) request.WeightErrorIndex = i;
                else request.Weights.Add(weight);
            }
            return null;
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, SketchInfoResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.CountMin(e).CountMinInfoAsync(c, r, t), CountMinReplies.Info);
        }

        #endregion
    }
}
