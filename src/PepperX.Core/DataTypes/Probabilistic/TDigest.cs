namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// A merging t-digest, a port of the <c>t-digest-c</c> library RedisBloom 8.12 bundles (<c>tdigest.c</c>): a node
    /// buffer of <c>6 * compression + 10</c> centroids, unmerged samples appended until the buffer is nearly full,
    /// compression that sorts with the library's introsort (three-way partitioning, median-of-three pivot, heap-sort
    /// fallback, insertion sort below 17 elements) and merges with the <c>q(1 - q)</c> size bound, and the library's
    /// interpolation for quantiles, CDF, ranks, and trimmed means. Floating-point operations follow the C order of
    /// evaluation, so results match Redis on x86-64. The value behind <c>TDIGEST.*</c> (Redis type <c>TDIS-TYPE</c>).
    /// <para>Note that reads (<see cref="Quantile"/>, <see cref="Cdf"/>, <see cref="TrimmedMean"/>) compress first,
    /// as in Redis, so they can change the digest's state.</para>
    /// <para>Image: <see cref="Capacity"/> nodes of (mean as IEEE double, weight as signed 64-bit), little-endian.</para>
    /// </summary>
    public sealed class TDigest : ProbabilisticSketch
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum ValueType => ValueTypeEnum.TDigest;

        /// <summary>Compression.</summary>
        public double Compression { get; }

        /// <summary>Smallest value added (<see cref="Double.MaxValue"/> when empty).</summary>
        public double Min { get; private set; }

        /// <summary>Largest value added (<c>-</c><see cref="Double.MaxValue"/> when empty).</summary>
        public double Max { get; private set; }

        /// <summary>Node capacity (<c>cap</c>).</summary>
        public int Capacity { get; }

        /// <summary>Merged centroids at the front of the buffer.</summary>
        public int MergedNodes { get; private set; }

        /// <summary>Buffered, unmerged samples after them.</summary>
        public int UnmergedNodes { get; private set; }

        /// <summary>Compressions run so far.</summary>
        public long TotalCompressions { get; private set; }

        /// <summary>Weight of the merged centroids.</summary>
        public long MergedWeight { get; private set; }

        /// <summary>Weight of the unmerged samples.</summary>
        public long UnmergedWeight { get; private set; }

        /// <summary>Observations (merged plus unmerged weight, <c>td_size</c>).</summary>
        public long Size => MergedWeight + UnmergedWeight;

        /// <summary><c>TDigestMemUsage</c>: the structure (80 bytes) and 16 bytes per node.</summary>
        public override long AllocatedBytes => StructBytes + 16L * Capacity;

        /// <inheritdoc/>
        public override long MemberCount => Size;

        /// <summary>Size of the C <c>td_histogram</c> structure on x86-64.</summary>
        public static long StructBytes => 80;

        /// <summary>Default compression (100).</summary>
        public static long DefaultCompression => 100;

        #endregion

        #region Private-Members

        private const int InsertionSortThreshold = 16;
        private const double Pi = 3.14159265358979323846;
        private readonly SketchBytes _Nodes;
        private readonly List<SketchBytes> _Regions = new List<SketchBytes>();

        #endregion

        #region Constructors-and-Factories

        private TDigest(double compression, int capacity, SketchPageTracker? tracker) : base(tracker)
        {
            Compression = compression;
            Capacity = capacity;
            _Nodes = new SketchBytes(16L * capacity, Pages);
            _Regions.Add(_Nodes);
            Relayout();
            Min = Double.MaxValue;
            Max = -Double.MaxValue;
        }

        /// <summary>
        /// Create an empty digest (<c>td_init</c>).
        /// </summary>
        /// <param name="compression">Compression.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>The digest, or null when the compression is invalid or the allocation is refused.</returns>
        public static TDigest? Create(double compression, long maxBytes)
        {
            int capacity;
            if (!TryCapacity(compression, out capacity)) return null;
            if (16L * capacity > maxBytes) return null;
            return new TDigest(compression, capacity, null);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The node capacity for a compression (<c>capacity_from_compression</c>).
        /// </summary>
        /// <param name="compression">Compression.</param>
        /// <param name="capacity">Capacity.</param>
        /// <returns>False when rejected.</returns>
        public static bool TryCapacity(double compression, out int capacity)
        {
            capacity = 0;
            if (!Double.IsFinite(compression) || compression <= 0 || compression > Int32.MaxValue) return false;
            ulong cap = 6UL * (ulong)compression + 10UL;
            if (cap > Int32.MaxValue) return false;
            capacity = (int)cap;
            return true;
        }

        /// <summary>
        /// Empty the digest (<c>td_reset</c>).
        /// </summary>
        public void Reset()
        {
            Min = Double.MaxValue;
            Max = -Double.MaxValue;
            MergedNodes = 0;
            MergedWeight = 0;
            UnmergedNodes = 0;
            UnmergedWeight = 0;
            TotalCompressions = 0;
            _Nodes.Clear();
        }

        /// <summary>
        /// Add a sample with a weight (<c>td_add</c>).
        /// </summary>
        /// <param name="mean">Value (must be finite).</param>
        /// <param name="weight">Weight.</param>
        /// <returns>0 on success, nonzero when rejected (non-finite value) or on overflow.</returns>
        public int Add(double mean, long weight)
        {
            if (!Double.IsFinite(mean)) return 22;
            if (MergedNodes + UnmergedNodes >= Capacity - 1)
            {
                int rc = Compress();
                if (rc != 0) return rc;
            }
            int pos = MergedNodes + UnmergedNodes;
            if (pos >= Capacity) return 33;
            if (!AddSafe(UnmergedWeight, weight)) return 33;
            long newUnmerged = UnmergedWeight + weight;
            if (!AddSafe(newUnmerged, MergedWeight)) return 33;
            long newTotal = newUnmerged + MergedWeight;
            if (Overflows(newUnmerged, newTotal)) return 33;

            if (mean < Min) Min = mean;
            if (mean > Max) Max = mean;
            SetMean(pos, mean);
            SetWeight(pos, weight);
            UnmergedNodes++;
            UnmergedWeight = newUnmerged;
            return 0;
        }

        /// <summary>
        /// Merge the buffered samples into centroids (<c>td_compress</c>).
        /// </summary>
        /// <returns>0 on success, nonzero on overflow.</returns>
        public int Compress()
        {
            if (UnmergedNodes == 0) return 0;
            int n = MergedNodes + UnmergedNodes;
            double[] means = new double[n];
            long[] weights = new long[n];
            for (int i = 0; i < n; i++)
            {
                means[i] = GetMean(i);
                weights[i] = GetWeight(i);
            }
            Sort(means, weights, 0, n - 1);

            double totalWeight = (double)MergedWeight + (double)UnmergedWeight;
            if (Double.IsPositiveInfinity((double)UnmergedWeight) || Double.IsPositiveInfinity(totalWeight)
                || Double.IsPositiveInfinity(2 * Pi * totalWeight * Math.Log(totalWeight)))
            {
                WriteNodes(means, weights, n);
                return 33;
            }
            if (totalWeight <= 1)
            {
                WriteNodes(means, weights, n);
                MergedNodes = MergedNodes + UnmergedNodes;
                MergedWeight = (long)totalWeight;
                UnmergedNodes = 0;
                UnmergedWeight = 0;
                TotalCompressions++;
                return 0;
            }
            double denom = 2 * Pi * totalWeight * Math.Log(totalWeight);
            if (Double.IsPositiveInfinity(denom))
            {
                WriteNodes(means, weights, n);
                return 33;
            }
            double normalizer = Compression / denom;
            if (Double.IsPositiveInfinity(normalizer))
            {
                WriteNodes(means, weights, n);
                return 33;
            }

            int cur = 0;
            double weightSoFar = 0;
            for (int i = 1; i < n; i++)
            {
                double proposed = (double)weights[cur] + (double)weights[i];
                double z = proposed * normalizer;
                double q0 = weightSoFar / totalWeight;
                double q2 = (weightSoFar + proposed) / totalWeight;
                bool shouldAdd = (z <= (q0 * (1 - q0))) && (z <= (q2 * (1 - q2)));
                if (shouldAdd)
                {
                    weights[cur] += weights[i];
                    double delta = means[i] - means[cur];
                    double weightedDelta = (delta * weights[i]) / weights[cur];
                    means[cur] += weightedDelta;
                }
                else
                {
                    weightSoFar += weights[cur];
                    cur++;
                    weights[cur] = weights[i];
                    means[cur] = means[i];
                }
                if (cur != i)
                {
                    weights[i] = 0;
                    means[i] = 0.0;
                }
            }
            WriteNodes(means, weights, n);
            MergedNodes = cur + 1;
            MergedWeight = (long)totalWeight;
            UnmergedNodes = 0;
            UnmergedWeight = 0;
            TotalCompressions++;
            return 0;
        }

        /// <summary>
        /// Add every centroid of another digest (<c>td_merge</c>; both are compressed first).
        /// </summary>
        /// <param name="from">Source.</param>
        /// <returns>0 on success, nonzero on overflow.</returns>
        public int Merge(TDigest from)
        {
            if (from == null) throw new ArgumentNullException(nameof(from));
            if (Compress() != 0) return 33;
            if (from.Compress() != 0) return 33;
            int pos = from.MergedNodes + from.UnmergedNodes;
            CommandBudget.Work(64L * pos);
            for (int i = 0; i < pos; i++)
            {
                if (Add(from.GetMean(i), from.GetWeight(i)) != 0) return 33;
            }
            return 0;
        }

        /// <summary>
        /// Fraction of observations at or below a value (<c>td_cdf</c>); NaN when empty.
        /// </summary>
        /// <param name="val">Value.</param>
        /// <returns>CDF.</returns>
        public double Cdf(double val)
        {
            Compress();
            if (MergedNodes == 0) return Double.NaN;
            if (val < Min) return 0;
            if (val > Max) return 1;
            if (MergedNodes == 1)
            {
                double width = Max - Min;
                if (val - Min <= width) return 0.5;
                return (val - Min) / width;
            }
            int n = MergedNodes;
            double leftMean = GetMean(0);
            double leftWeight = (double)GetWeight(0);
            double mergedWeight = (double)MergedWeight;
            if (val < leftMean)
            {
                double width = leftMean - Min;
                if (width > 0)
                {
                    if (val == Min) return 0.5 / mergedWeight;
                    return (1 + (val - Min) / width * (leftWeight / 2 - 1)) / mergedWeight;
                }
                return 0;
            }
            double rightMean = GetMean(n - 1);
            double rightWeight = (double)GetWeight(n - 1);
            if (val > rightMean)
            {
                double width = Max - rightMean;
                if (width > 0)
                {
                    if (val == Max) return 1 - 0.5 / mergedWeight;
                    double dq = (1 + (Max - val) / width * (rightWeight / 2 - 1)) / mergedWeight;
                    return 1 - dq;
                }
                return 1;
            }
            double weightSoFar = 0;
            for (int it = 0; it < n - 1; it++)
            {
                if (GetMean(it) == val)
                {
                    double dw = 0;
                    while (it < n && GetMean(it) == val)
                    {
                        dw += (double)GetWeight(it);
                        it++;
                    }
                    return (weightSoFar + dw / 2) / (double)MergedWeight;
                }
                else if (GetMean(it) <= val && val < GetMean(it + 1))
                {
                    double nodeWeight = (double)GetWeight(it);
                    double nodeWeightNext = (double)GetWeight(it + 1);
                    double nodeMean = GetMean(it);
                    double nodeMeanNext = GetMean(it + 1);
                    if (nodeMeanNext - nodeMean > 0)
                    {
                        double leftExcluded = 0;
                        double rightExcluded = 0;
                        if (nodeWeight == 1)
                        {
                            if (nodeWeightNext == 1) return (weightSoFar + 1) / mergedWeight;
                            leftExcluded = 0.5;
                        }
                        else if (nodeWeightNext == 1)
                        {
                            rightExcluded = 0.5;
                        }
                        double dw = (nodeWeight + nodeWeightNext) / 2;
                        double dwNoSingleton = dw - leftExcluded - rightExcluded;
                        double baseWeight = weightSoFar + nodeWeight / 2 + leftExcluded;
                        return (baseWeight + dwNoSingleton * (val - nodeMean) / (nodeMeanNext - nodeMean)) / mergedWeight;
                    }
                    else
                    {
                        double dw = (nodeWeight + nodeWeightNext) / 2;
                        return (weightSoFar + dw) / mergedWeight;
                    }
                }
                else
                {
                    weightSoFar += (double)GetWeight(it);
                }
            }
            return 1 - 0.5 / mergedWeight;
        }

        /// <summary>
        /// The value at a quantile (<c>td_quantile</c>, used by <c>TDIGEST.BYRANK</c>); NaN when empty or out of [0, 1].
        /// </summary>
        /// <param name="q">Quantile.</param>
        /// <returns>Value.</returns>
        public double Quantile(double q)
        {
            Compress();
            if (q < 0.0 || q > 1.0 || MergedNodes == 0) return Double.NaN;
            if (MergedNodes == 1) return GetMean(0);
            double index = q * (double)MergedWeight;
            if (index < 1) return Min;
            int n = MergedNodes;
            double leftWeight = (double)GetWeight(0);
            double weightSoFar = leftWeight / 2;
            int nodePos = 0;
            return IterateToIndex(index, leftWeight, n, ref weightSoFar, ref nodePos);
        }

        /// <summary>
        /// Values at an ascending run of quantiles (<c>td_quantiles</c>, used by <c>TDIGEST.QUANTILE</c>); unlike
        /// <see cref="Quantile"/> it has no <c>index &lt; 1</c> shortcut and carries its position from one quantile to
        /// the next.
        /// </summary>
        /// <param name="quantiles">Quantiles (ascending).</param>
        /// <param name="values">Results, same length.</param>
        public void Quantiles(IReadOnlyList<double> quantiles, double[] values)
        {
            if (quantiles == null) throw new ArgumentNullException(nameof(quantiles));
            if (values == null) throw new ArgumentNullException(nameof(values));
            Compress();
            int n = MergedNodes;
            if (n == 0)
            {
                for (int i = 0; i < quantiles.Count; i++) values[i] = Double.NaN;
                return;
            }
            if (n == 1)
            {
                for (int i = 0; i < quantiles.Count; i++)
                {
                    double q = quantiles[i];
                    values[i] = (q < 0.0 || q > 1.0) ? Double.NaN : GetMean(0);
                }
                return;
            }
            double leftWeight = (double)GetWeight(0);
            double weightSoFar = leftWeight / 2;
            int nodePos = 0;
            for (int i = 0; i < quantiles.Count; i++)
            {
                double index = quantiles[i] * (double)MergedWeight;
                values[i] = IterateToIndex(index, leftWeight, n, ref weightSoFar, ref nodePos);
            }
        }

        /// <summary>
        /// Mean of the values between two cut quantiles (<c>td_trimmed_mean</c>).
        /// </summary>
        /// <param name="leftmostCut">Low cut in [0, 1].</param>
        /// <param name="rightmostCut">High cut in [0, 1].</param>
        /// <returns>Mean, or NaN when empty.</returns>
        public double TrimmedMean(double leftmostCut, double rightmostCut)
        {
            Compress();
            if (MergedNodes == 0 || leftmostCut < 0.0 || leftmostCut > 1.0 || rightmostCut < 0.0 || rightmostCut > 1.0) return Double.NaN;
            if (MergedNodes == 1) return GetMean(0);
            double leftmostWeight = Math.Floor((double)MergedWeight * leftmostCut);
            double rightmostWeight = Math.Ceiling((double)MergedWeight * rightmostCut);
            double countDone = 0;
            double trimmedSum = 0;
            double trimmedCount = 0;
            for (int i = 0; i < MergedNodes; i++)
            {
                double nWeight = (double)GetWeight(i);
                double countAdd = nWeight;
                countAdd -= Math.Min(Math.Max(0, leftmostWeight - countDone), countAdd);
                countAdd = Math.Min(Math.Max(0, rightmostWeight - countDone), countAdd);
                countDone += nWeight;
                trimmedSum += GetMean(i) * countAdd;
                trimmedCount += countAdd;
                if (countDone >= rightmostWeight) break;
            }
            return trimmedSum / trimmedCount;
        }

        /// <summary>
        /// The mean of node <c>i</c>.
        /// </summary>
        /// <param name="i">Node index.</param>
        /// <returns>Mean.</returns>
        public double GetMean(int i)
        {
            return _Nodes.GetDouble(16L * i);
        }

        /// <summary>
        /// The weight of node <c>i</c>.
        /// </summary>
        /// <param name="i">Node index.</param>
        /// <returns>Weight.</returns>
        public long GetWeight(int i)
        {
            return (long)_Nodes.GetUInt64(16L * i + 8);
        }

        /// <inheritdoc/>
        public override void WriteParameters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("Compression", Compression);
            writer.WriteNumber("Capacity", Capacity);
            writer.WriteEndObject();
        }

        /// <inheritdoc/>
        public override void WriteCounters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("Min", Min);
            writer.WriteNumber("Max", Max);
            writer.WriteNumber("MergedNodes", MergedNodes);
            writer.WriteNumber("UnmergedNodes", UnmergedNodes);
            writer.WriteNumber("TotalCompressions", TotalCompressions);
            writer.WriteNumber("MergedWeight", MergedWeight);
            writer.WriteNumber("UnmergedWeight", UnmergedWeight);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Rebuild a digest from its stored header and image.
        /// </summary>
        /// <param name="parameters">Parameters object.</param>
        /// <param name="counters">Counters object.</param>
        /// <param name="image">Image source.</param>
        /// <param name="tracker">Tracker.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>Digest.</returns>
        public static TDigest Load(JsonElement parameters, JsonElement counters, SketchImageSource image, SketchPageTracker tracker, long maxBytes)
        {
            double compression = parameters.GetProperty("Compression").GetDouble();
            int capacity;
            if (!TryCapacity(compression, out capacity) || capacity != parameters.GetProperty("Capacity").GetInt32() || 16L * capacity > maxBytes)
            {
                throw new FormatException("Invalid t-digest header.");
            }
            TDigest t = new TDigest(compression, capacity, tracker);
            t.Min = counters.GetProperty("Min").GetDouble();
            t.Max = counters.GetProperty("Max").GetDouble();
            t.MergedNodes = counters.GetProperty("MergedNodes").GetInt32();
            t.UnmergedNodes = counters.GetProperty("UnmergedNodes").GetInt32();
            t.TotalCompressions = counters.GetProperty("TotalCompressions").GetInt64();
            t.MergedWeight = counters.GetProperty("MergedWeight").GetInt64();
            t.UnmergedWeight = counters.GetProperty("UnmergedWeight").GetInt64();
            if (t.MergedNodes < 0 || t.UnmergedNodes < 0 || (long)t.MergedNodes + t.UnmergedNodes > capacity || t.MergedWeight < 0 || t.UnmergedWeight < 0)
            {
                throw new FormatException("Invalid t-digest counters.");
            }
            t._Nodes.Load(image);
            return t;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override IReadOnlyList<SketchBytes> Regions => _Regions;

        #endregion

        #region Private-Methods

        private void SetMean(int i, double value)
        {
            _Nodes.SetDouble(16L * i, value);
        }

        private void SetWeight(int i, long value)
        {
            _Nodes.SetUInt64(16L * i + 8, (ulong)value);
        }

        private void WriteNodes(double[] means, long[] weights, int n)
        {
            for (int i = 0; i < n; i++)
            {
                SetMean(i, means[i]);
                SetWeight(i, weights[i]);
            }
        }

        private static bool AddSafe(long a, long b)
        {
            if (b < 0) return a >= unchecked(Int64.MaxValue - b);
            return a <= Int64.MaxValue - b;
        }

        private static bool Overflows(long unmerged, long total)
        {
            double u = unmerged;
            double t = total;
            if (Double.IsPositiveInfinity(u) || Double.IsPositiveInfinity(t)) return true;
            return Double.IsPositiveInfinity(2 * Pi * t * Math.Log(t));
        }

        private static double WeightedAverageSorted(double x1, double w1, double x2, double w2)
        {
            double x = (x1 * w1 + x2 * w2) / (w1 + w2);
            double lo = x < x2 ? x : x2;
            return x1 > lo ? x1 : lo;
        }

        private static double WeightedAverage(double x1, double w1, double x2, double w2)
        {
            if (x1 <= x2) return WeightedAverageSorted(x1, w1, x2, w2);
            return WeightedAverageSorted(x2, w2, x1, w1);
        }

        private double IterateToIndex(double index, double leftWeight, int totalCentroids, ref double weightSoFar, ref int nodePos)
        {
            if (leftWeight > 1 && index < leftWeight / 2)
            {
                return Min + (index - 1) / (leftWeight / 2 - 1) * (GetMean(0) - Min);
            }
            if (index > MergedWeight - 1) return Max;

            double rightWeight = (double)GetWeight(totalCentroids - 1);
            double rightMean = GetMean(totalCentroids - 1);
            if (rightWeight > 1 && (double)MergedWeight - index <= rightWeight / 2)
            {
                return Max - ((double)MergedWeight - index - 1) / (rightWeight / 2 - 1) * (Max - rightMean);
            }

            for (; nodePos < totalCentroids - 1; nodePos++)
            {
                int i = nodePos;
                double nodeWeight = (double)GetWeight(i);
                double nodeWeightNext = (double)GetWeight(i + 1);
                double nodeMean = GetMean(i);
                double nodeMeanNext = GetMean(i + 1);
                double dw = (nodeWeight + nodeWeightNext) / 2;
                if (weightSoFar + dw > index)
                {
                    double leftUnit = 0;
                    if (nodeWeight == 1)
                    {
                        if (index - weightSoFar < 0.5) return nodeMean;
                        leftUnit = 0.5;
                    }
                    double rightUnit = 0;
                    if (nodeWeightNext == 1)
                    {
                        if (weightSoFar + dw - index <= 0.5) return nodeMeanNext;
                        rightUnit = 0.5;
                    }
                    double z1 = index - weightSoFar - leftUnit;
                    double z2 = weightSoFar + dw - index - rightUnit;
                    return WeightedAverage(nodeMean, z2, nodeMeanNext, z1);
                }
                weightSoFar += dw;
            }

            double zz1 = index - MergedWeight - rightWeight / 2.0;
            double zz2 = rightWeight / 2 - zz1;
            return WeightedAverage(rightMean, zz1, Max, zz2);
        }

        private static void Sort(double[] means, long[] weights, int lo, int hi)
        {
            if (lo >= hi) return;
            int depthLimit = 0;
            for (int t = hi - lo + 1; t > 1; t >>= 1) depthLimit += 2;
            IntroSort(means, weights, lo, hi, depthLimit);
        }

        private static void IntroSort(double[] means, long[] weights, int lo, int hi, int depthLimit)
        {
            while (hi - lo > InsertionSortThreshold)
            {
                if (depthLimit == 0)
                {
                    HeapSort(means, weights, lo, hi);
                    return;
                }
                depthLimit--;
                int mid = lo + (hi - lo) / 2;
                double pivot = MedianOfThree(means, weights, lo, mid, hi);
                int lt = lo;
                int i = lo;
                int gt = hi;
                while (i <= gt)
                {
                    double v = means[i];
                    if (v < pivot)
                    {
                        Swap(means, weights, i, lt);
                        lt++;
                        i++;
                    }
                    else if (pivot < v)
                    {
                        Swap(means, weights, i, gt);
                        gt--;
                    }
                    else
                    {
                        i++;
                    }
                }
                int leftSize = lt - lo;
                int rightSize = hi - gt;
                if (leftSize < rightSize)
                {
                    if (leftSize > 1) IntroSort(means, weights, lo, lt - 1, depthLimit);
                    lo = gt + 1;
                }
                else
                {
                    if (rightSize > 1) IntroSort(means, weights, gt + 1, hi, depthLimit);
                    hi = lt - 1;
                }
            }
            InsertionSort(means, weights, lo, hi);
        }

        private static void InsertionSort(double[] means, long[] weights, int lo, int hi)
        {
            for (int i = lo + 1; i <= hi; i++)
            {
                double m = means[i];
                long w = weights[i];
                int j = i - 1;
                while (j >= lo && m < means[j])
                {
                    means[j + 1] = means[j];
                    weights[j + 1] = weights[j];
                    j--;
                }
                means[j + 1] = m;
                weights[j + 1] = w;
            }
        }

        private static void SiftDown(double[] means, long[] weights, int lo, int i, int n)
        {
            while (i < n / 2)
            {
                int child = 2 * i + 1;
                if (child + 1 < n && means[lo + child] < means[lo + child + 1]) child++;
                if (!(means[lo + i] < means[lo + child])) break;
                Swap(means, weights, lo + i, lo + child);
                i = child;
            }
        }

        private static void HeapSort(double[] means, long[] weights, int lo, int hi)
        {
            int n = hi - lo + 1;
            for (int i = n / 2 - 1; i >= 0; i--) SiftDown(means, weights, lo, i, n);
            for (int end = n - 1; end > 0; end--)
            {
                Swap(means, weights, lo, lo + end);
                SiftDown(means, weights, lo, 0, end);
            }
        }

        private static double MedianOfThree(double[] means, long[] weights, int lo, int mid, int hi)
        {
            if (means[mid] < means[lo]) Swap(means, weights, lo, mid);
            if (means[hi] < means[lo]) Swap(means, weights, lo, hi);
            if (means[hi] < means[mid]) Swap(means, weights, mid, hi);
            return means[mid];
        }

        private static void Swap(double[] means, long[] weights, int i, int j)
        {
            double m = means[i];
            means[i] = means[j];
            means[j] = m;
            long w = weights[i];
            weights[i] = weights[j];
            weights[j] = w;
        }

        #endregion
    }
}
