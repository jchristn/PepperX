namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reference implementations of the <c>TDIGEST.*</c> commands over <see cref="TDigest"/>, ported from
    /// RedisBloom 8.12's <c>rm_tdigest.c</c>. Reads that compress the digest (as Redis's do) set
    /// <see cref="SketchKeyState.StateChanged"/> without <see cref="SketchKeyState.Written"/>.
    /// </summary>
    public static class TDigestOperations
    {
        #region Public-Members

        /// <summary><c>ERR T-Digest: key does not exist</c>.</summary>
        public static string KeyMissing => "ERR T-Digest: key does not exist";

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>TDIGEST.CREATE</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>OK.</returns>
        public static OkResult Create(SketchKeyState state, TDigestCreateRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!state.IsMissing) throw new CommandException(state.Sketch is TDigest ? "ERR T-Digest: key already exists" : RedisErrors.WrongType);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            TDigest? td = TDigest.Create(request.Compression, settings.MaxSketchBytes);
            if (td == null) throw new CommandException("ERR T-Digest: allocation failed");
            state.Create(td);
            return new OkResult();
        }

        /// <summary>
        /// <c>TDIGEST.RESET</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>OK.</returns>
        public static OkResult Reset(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            TDigest td = Require(state);
            td.Reset();
            state.MarkWritten();
            return new OkResult();
        }

        /// <summary>
        /// <c>TDIGEST.ADD</c>. Values added before an overflow stay added (the state is marked changed before
        /// the error is thrown).
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>OK.</returns>
        public static OkResult Add(SketchKeyState state, TDigestAddRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TDigest td = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            state.MarkWritten();
            foreach (double v in request.Values)
            {
                if (td.Add(v, 1) != 0) throw new CommandException("ERR T-Digest: overflow detected");
            }
            return new OkResult();
        }

        /// <summary>
        /// <c>TDIGEST.MERGE</c>: a new destination digest with the chosen compression, filled with the
        /// destination's old contents (unless <c>OVERRIDE</c>) and every source. Compressing the sources can change
        /// their state.
        /// </summary>
        /// <param name="destination">Destination state.</param>
        /// <param name="sources">Source states aligned with the request's sources (the destination's own state
        /// object where a source names it).</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>OK.</returns>
        public static OkResult Merge(SketchKeyState destination, IReadOnlyList<SketchKeyState> sources, TDigestMergeRequest request, ProbabilisticSettings settings)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            TDigest? start = null;
            if (!destination.IsMissing)
            {
                start = destination.Sketch as TDigest;
                if (start == null) throw new CommandException(RedisErrors.WrongType);
            }
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);

            bool toExists = start != null;
            long compression = start != null ? (long)start.Compression : 0;
            bool useMax = !toExists;
            if (request.Compression.HasValue)
            {
                useMax = false;
                compression = request.Compression.Value;
            }
            else if (request.Override)
            {
                useMax = true;
                compression = 0;
            }

            List<TDigest> from = new List<TDigest>();
            for (int i = 0; i < request.Sources.Count; i++)
            {
                SketchKeyState s = sources[i];
                TDigest td;
                if (ReferenceEquals(s, destination) || String.Equals(s.Key, destination.Key, StringComparison.Ordinal))
                {
                    if (start == null) throw new CommandException(KeyMissing);
                    td = start;
                }
                else
                {
                    td = Require(s);
                }
                from.Add(td);
                if (useMax)
                {
                    long c = (long)td.Compression;
                    if (c > compression) compression = c;
                }
            }

            TDigest? to = TDigest.Create(compression, settings.MaxSketchBytes);
            if (to == null) throw new CommandException("ERR T-Digest: allocation of destination digest failed");
            if (start != null && !request.Override)
            {
                if (start.UnmergedNodes > 0) destination.StateChanged = true;
                to.Merge(start);
            }
            for (int i = 0; i < from.Count; i++)
            {
                if (from[i].UnmergedNodes > 0) sources[i].StateChanged = true;
                if (to.Merge(from[i]) != 0) throw new CommandException("ERR T-Digest: overflow detected");
            }
            destination.Replace(to);
            return new OkResult();
        }

        /// <summary>
        /// <c>TDIGEST.MIN</c> (<paramref name="max"/> false) and <c>TDIGEST.MAX</c>: NaN when empty.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="max">True for <c>MAX</c>.</param>
        /// <returns>One value.</returns>
        public static SketchDoublesResult MinMax(SketchKeyState state, KeyRequest request, bool max)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            TDigest td = Require(state);
            double v = td.Size > 0 ? (max ? td.Max : td.Min) : Double.NaN;
            return new SketchDoublesResult { Values = new List<double> { v } };
        }

        /// <summary>
        /// <c>TDIGEST.RANK</c> and <c>TDIGEST.REVRANK</c>: -2 when empty, -1 or the size outside [min, max], else
        /// the CDF scaled and rounded as Redis does.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request (values).</param>
        /// <param name="reverse">True for <c>REVRANK</c>.</param>
        /// <returns>Ranks.</returns>
        public static SketchItemsResult Rank(SketchKeyState state, TDigestValuesRequest request, bool reverse)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TDigest td = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            bool unmerged = td.UnmergedNodes > 0;
            double size = td.Size;
            double min = td.Min;
            double max = td.Max;
            SketchItemsResult result = new SketchItemsResult();
            foreach (double v in request.Values)
            {
                double rank;
                if (size == 0)
                {
                    rank = -2;
                }
                else if (v < min)
                {
                    rank = reverse ? size : -1;
                }
                else if (v > max)
                {
                    rank = reverse ? -1 : size;
                }
                else
                {
                    double cdf = td.Cdf(v);
                    double prior = cdf * size;
                    double absolute = reverse ? RoundC(prior) : HalfRoundDown(prior);
                    rank = reverse ? RoundC(size - absolute) : absolute;
                }
                result.Values.Add(ToLongC(rank));
                result.Errors.Add(null);
            }
            Compressed(state, td, unmerged);
            return result;
        }

        /// <summary>
        /// <c>TDIGEST.BYRANK</c> and <c>TDIGEST.BYREVRANK</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request (ranks).</param>
        /// <param name="reverse">True for <c>BYREVRANK</c>.</param>
        /// <returns>Values.</returns>
        public static SketchDoublesResult ByRank(SketchKeyState state, TDigestValuesRequest request, bool reverse)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TDigest td = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            bool unmerged = td.UnmergedNodes > 0;
            double size = td.Size;
            double min = td.Min;
            double max = td.Max;
            SketchDoublesResult result = new SketchDoublesResult();
            foreach (long r in request.Ranks)
            {
                double rank = r;
                if (size == 0) result.Values.Add(Double.NaN);
                else if (rank == 0) result.Values.Add(reverse ? max : min);
                else if (rank >= size) result.Values.Add(reverse ? Double.NegativeInfinity : Double.PositiveInfinity);
                else result.Values.Add(td.Quantile((reverse ? (size - rank - 1) : rank) / size));
            }
            Compressed(state, td, unmerged);
            return result;
        }

        /// <summary>
        /// <c>TDIGEST.QUANTILE</c>: quantiles evaluated in ascending runs, as Redis does.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request (quantiles).</param>
        /// <returns>Values.</returns>
        public static SketchDoublesResult Quantile(SketchKeyState state, TDigestValuesRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TDigest td = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            bool unmerged = td.UnmergedNodes > 0;
            int n = request.Values.Count;
            double[] values = new double[n];
            for (int i = 0; i < n; i++)
            {
                int start = i;
                while (i < n - 1 && request.Values[i] <= request.Values[i + 1]) i++;
                List<double> run = request.Values.GetRange(start, i - start + 1);
                double[] part = new double[run.Count];
                td.Quantiles(run, part);
                Array.Copy(part, 0, values, start, part.Length);
            }
            Compressed(state, td, unmerged);
            return new SketchDoublesResult { Values = new List<double>(values) };
        }

        /// <summary>
        /// <c>TDIGEST.CDF</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request (values).</param>
        /// <returns>Fractions.</returns>
        public static SketchDoublesResult Cdf(SketchKeyState state, TDigestValuesRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TDigest td = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            bool unmerged = td.UnmergedNodes > 0;
            SketchDoublesResult result = new SketchDoublesResult();
            foreach (double v in request.Values) result.Values.Add(td.Cdf(v));
            Compressed(state, td, unmerged);
            return result;
        }

        /// <summary>
        /// <c>TDIGEST.TRIMMED_MEAN</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>One value.</returns>
        public static SketchDoublesResult TrimmedMean(SketchKeyState state, TDigestTrimmedMeanRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TDigest td = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            bool unmerged = td.UnmergedNodes > 0;
            double v = td.TrimmedMean(request.Low, request.High);
            Compressed(state, td, unmerged);
            return new SketchDoublesResult { Values = new List<double> { v } };
        }

        /// <summary>
        /// <c>TDIGEST.INFO</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Fields.</returns>
        public static SketchInfoResult Info(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            TDigest td = Require(state);
            return new SketchInfoResult
            {
                Fields = new List<SketchInfoField>
                {
                    SketchInfoField.Int("Compression", (long)td.Compression),
                    SketchInfoField.Int("Capacity", td.Capacity),
                    SketchInfoField.Int("Merged nodes", td.MergedNodes),
                    SketchInfoField.Int("Unmerged nodes", td.UnmergedNodes),
                    SketchInfoField.Int("Merged weight", td.MergedWeight),
                    SketchInfoField.Int("Unmerged weight", td.UnmergedWeight),
                    SketchInfoField.Int("Observations", td.UnmergedWeight + td.MergedWeight),
                    SketchInfoField.Int("Total compressions", td.TotalCompressions),
                    SketchInfoField.Int("Memory usage", td.AllocatedBytes)
                }
            };
        }

        #endregion

        #region Private-Methods

        private static TDigest Require(SketchKeyState state)
        {
            if (state.IsMissing) throw new CommandException(KeyMissing);
            TDigest? td = state.Sketch as TDigest;
            if (td == null) throw new CommandException(RedisErrors.WrongType);
            return td;
        }

        private static void Compressed(SketchKeyState state, TDigest td, bool hadUnmerged)
        {
            if (hadUnmerged && td.UnmergedNodes == 0) state.StateChanged = true;
        }

        private static double RoundC(double x)
        {
            return Math.Round(x, MidpointRounding.AwayFromZero);
        }

        private static double HalfRoundDown(double f)
        {
            double intPart = Math.Truncate(f);
            double frac = f - intPart;
            if (Math.Abs(frac) <= 0.5) return intPart;
            return intPart >= 0.0 ? intPart + 1.0 : intPart - 1.0;
        }

        private static long ToLongC(double v)
        {
            if (Double.IsNaN(v)) return Int64.MinValue;
            if (v >= 9223372036854775807.0) return Int64.MinValue;
            if (v < -9223372036854775808.0) return Int64.MinValue;
            return (long)v;
        }

        #endregion
    }
}
