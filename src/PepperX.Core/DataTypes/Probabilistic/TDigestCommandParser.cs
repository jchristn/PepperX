namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the <c>TDIGEST.*</c> commands with RedisBloom 8.12's arity, argument checks, and error texts. Every
    /// argument error comes after the key check in Redis, so all are carried in the requests.
    /// </summary>
    public static class TDigestCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("TDIGEST.CREATE", -2, DataTypeFamilyEnum.TDigest, W, ParseCreate),
            new DataTypeCommandSpec("TDIGEST.RESET", 2, DataTypeFamilyEnum.TDigest, W, ParseReset),
            new DataTypeCommandSpec("TDIGEST.ADD", -3, DataTypeFamilyEnum.TDigest, W, ParseAdd),
            new DataTypeCommandSpec("TDIGEST.MERGE", -4, DataTypeFamilyEnum.TDigest, W | DataTypeCommandFlagsEnum.MovableKeys, ParseMerge),
            new DataTypeCommandSpec("TDIGEST.MIN", 2, DataTypeFamilyEnum.TDigest, R, ParseMinMax),
            new DataTypeCommandSpec("TDIGEST.MAX", 2, DataTypeFamilyEnum.TDigest, R, ParseMinMax),
            new DataTypeCommandSpec("TDIGEST.QUANTILE", -3, DataTypeFamilyEnum.TDigest, R, ParseQuantile),
            new DataTypeCommandSpec("TDIGEST.CDF", -3, DataTypeFamilyEnum.TDigest, R, ParseCdf),
            new DataTypeCommandSpec("TDIGEST.RANK", -3, DataTypeFamilyEnum.TDigest, R, ParseRank),
            new DataTypeCommandSpec("TDIGEST.REVRANK", -3, DataTypeFamilyEnum.TDigest, R, ParseRank),
            new DataTypeCommandSpec("TDIGEST.BYRANK", -3, DataTypeFamilyEnum.TDigest, R, ParseByRank),
            new DataTypeCommandSpec("TDIGEST.BYREVRANK", -3, DataTypeFamilyEnum.TDigest, R, ParseByRank),
            new DataTypeCommandSpec("TDIGEST.TRIMMED_MEAN", 4, DataTypeFamilyEnum.TDigest, R, ParseTrimmedMean),
            new DataTypeCommandSpec("TDIGEST.INFO", 2, DataTypeFamilyEnum.TDigest, R, ParseInfo)
        };

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum W = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private const DataTypeCommandFlagsEnum R = DataTypeCommandFlagsEnum.ReadOnly;

        #endregion

        #region Private-Methods

        private static string? Compression(CommandArguments args, int index, out long compression)
        {
            if (!SketchArgs.TryLong(args, index, out compression)) return "ERR T-Digest: error parsing compression parameter";
            if (compression <= 0) return "ERR T-Digest: compression parameter needs to be a positive integer";
            return null;
        }

        private static DataTypeCommand ParseCreate(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count != 2 && args.Count != 4) throw SketchArgs.WrongArity(spec);
            TDigestCreateRequest request = new TDigestCreateRequest { Key = args.Key(1), Compression = TDigest.DefaultCompression };
            if (args.Count == 4)
            {
                if (!args.Is(2, "COMPRESSION") && !args.Is(3, "COMPRESSION"))
                {
                    request.ArgumentError = "ERR T-Digest: wrong keyword";
                }
                else
                {
                    long compression;
                    request.ArgumentError = Compression(args, 3, out compression);
                    request.Compression = compression;
                }
            }
            return new DataTypeCommand<TDigestCreateRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestCreateAsync(c, r, t), TDigestReplies.Ok);
        }

        private static DataTypeCommand ParseReset(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestResetAsync(c, r, t), TDigestReplies.Ok);
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            TDigestAddRequest request = new TDigestAddRequest { Key = args.Key(1) };
            for (int i = 2; i < args.Count; i++)
            {
                double v;
                if (!SketchArgs.TryDouble(args, i, out v))
                {
                    request.ArgumentError = "ERR T-Digest: error parsing val parameter";
                    break;
                }
                if (Double.IsInfinity(v))
                {
                    request.ArgumentError = "ERR T-Digest: val parameter needs to be a finite number";
                    break;
                }
                request.Values.Add(v);
            }
            return new DataTypeCommand<TDigestAddRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestAddAsync(c, r, t), TDigestReplies.Ok);
        }

        private static DataTypeCommand ParseMerge(CommandArguments args, DataTypeCommandSpec spec)
        {
            TDigestMergeRequest request = new TDigestMergeRequest { Destination = args.Key(1) };
            request.ArgumentError = MergeError(args, spec, request);
            return new DataTypeCommand<TDigestMergeRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestMergeAsync(c, r, t), TDigestReplies.Ok);
        }

        private static string? MergeError(CommandArguments args, DataTypeCommandSpec spec, TDigestMergeRequest request)
        {
            long numKeys;
            if (!SketchArgs.TryLong(args, 2, out numKeys)) return "ERR T-Digest: error parsing numkeys";
            if (numKeys <= 0) return "ERR T-Digest: numkeys needs to be a positive integer";
            if (numKeys > args.Count - 3) return RedisErrors.WrongArgumentCount(spec.Name);
            int start = (int)numKeys + 3;
            if (start < args.Count)
            {
                int compressionLoc = SketchArgs.ArgIndex(args, "COMPRESSION", start);
                if (compressionLoc > -1)
                {
                    if (compressionLoc + 1 >= args.Count) return RedisErrors.WrongArgumentCount(spec.Name);
                    long compression;
                    string? error = Compression(args, compressionLoc + 1, out compression);
                    if (error != null) return error;
                    request.Compression = compression;
                }
                int overrideLoc = SketchArgs.ArgIndex(args, "OVERRIDE", start);
                if (overrideLoc > -1) request.Override = true;
                if (compressionLoc == -1 && overrideLoc == -1) return "ERR T-Digest: wrong keyword";
            }
            for (int i = 0; i < numKeys; i++) request.Sources.Add(args.Key(3 + i));
            return null;
        }

        private static DataTypeCommand ParseMinMax(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            if (spec.Name == "TDIGEST.MAX")
            {
                return new DataTypeCommand<KeyRequest, SketchDoublesResult>(spec, request,
                    (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestMaxAsync(c, r, t), TDigestReplies.Scalar);
            }
            return new DataTypeCommand<KeyRequest, SketchDoublesResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestMinAsync(c, r, t), TDigestReplies.Scalar);
        }

        private static DataTypeCommand ParseQuantile(CommandArguments args, DataTypeCommandSpec spec)
        {
            TDigestValuesRequest request = new TDigestValuesRequest { Key = args.Key(1) };
            for (int i = 2; i < args.Count; i++)
            {
                double q;
                if (!SketchArgs.TryDouble(args, i, out q))
                {
                    request.ArgumentError = "ERR T-Digest: error parsing quantile";
                    break;
                }
                if (q < 0 || q > 1.0)
                {
                    request.ArgumentError = "ERR T-Digest: quantile should be in [0,1]";
                    break;
                }
                request.Values.Add(q);
            }
            return new DataTypeCommand<TDigestValuesRequest, SketchDoublesResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestQuantileAsync(c, r, t), TDigestReplies.Doubles);
        }

        private static DataTypeCommand ParseCdf(CommandArguments args, DataTypeCommandSpec spec)
        {
            TDigestValuesRequest request = Values(args, "ERR T-Digest: error parsing cdf");
            return new DataTypeCommand<TDigestValuesRequest, SketchDoublesResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestCdfAsync(c, r, t), TDigestReplies.Doubles);
        }

        private static DataTypeCommand ParseRank(CommandArguments args, DataTypeCommandSpec spec)
        {
            TDigestValuesRequest request = Values(args, "ERR T-Digest: error parsing value");
            if (spec.Name == "TDIGEST.REVRANK")
            {
                return new DataTypeCommand<TDigestValuesRequest, SketchItemsResult>(spec, request,
                    (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestRevRankAsync(c, r, t), TDigestReplies.Ranks);
            }
            return new DataTypeCommand<TDigestValuesRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestRankAsync(c, r, t), TDigestReplies.Ranks);
        }

        private static TDigestValuesRequest Values(CommandArguments args, string error)
        {
            TDigestValuesRequest request = new TDigestValuesRequest { Key = args.Key(1) };
            for (int i = 2; i < args.Count; i++)
            {
                double v;
                if (!SketchArgs.TryDouble(args, i, out v))
                {
                    request.ArgumentError = error;
                    break;
                }
                request.Values.Add(v);
            }
            return request;
        }

        private static DataTypeCommand ParseByRank(CommandArguments args, DataTypeCommandSpec spec)
        {
            TDigestValuesRequest request = new TDigestValuesRequest { Key = args.Key(1) };
            for (int i = 2; i < args.Count; i++)
            {
                long rank;
                if (!SketchArgs.TryLong(args, i, out rank))
                {
                    request.ArgumentError = "ERR T-Digest: error parsing rank";
                    break;
                }
                if (rank < 0)
                {
                    request.ArgumentError = "ERR T-Digest: rank needs to be non negative";
                    break;
                }
                request.Ranks.Add(rank);
            }
            if (spec.Name == "TDIGEST.BYREVRANK")
            {
                return new DataTypeCommand<TDigestValuesRequest, SketchDoublesResult>(spec, request,
                    (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestByRevRankAsync(c, r, t), TDigestReplies.Doubles);
            }
            return new DataTypeCommand<TDigestValuesRequest, SketchDoublesResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestByRankAsync(c, r, t), TDigestReplies.Doubles);
        }

        private static DataTypeCommand ParseTrimmedMean(CommandArguments args, DataTypeCommandSpec spec)
        {
            TDigestTrimmedMeanRequest request = new TDigestTrimmedMeanRequest { Key = args.Key(1) };
            double low;
            double high;
            if (!SketchArgs.TryDouble(args, 2, out low)) request.ArgumentError = "ERR T-Digest: error parsing low_cut_percentile";
            else if (!SketchArgs.TryDouble(args, 3, out high)) request.ArgumentError = "ERR T-Digest: error parsing high_cut_percentile";
            else if (low < 0.0 || low > 1.0 || high < 0.0 || high > 1.0) request.ArgumentError = "ERR T-Digest: low_cut_percentile and high_cut_percentile should be in [0,1]";
            else if (low >= high) request.ArgumentError = "ERR T-Digest: low_cut_percentile should be lower than high_cut_percentile";
            else
            {
                request.Low = low;
                request.High = high;
            }
            return new DataTypeCommand<TDigestTrimmedMeanRequest, SketchDoublesResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestTrimmedMeanAsync(c, r, t), TDigestReplies.Scalar);
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, SketchInfoResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.TDigest(e).TDigestInfoAsync(c, r, t), TDigestReplies.Info);
        }

        #endregion
    }
}
