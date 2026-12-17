namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The ratio of two measurements, taken pairwise: one pair per round, so whatever a round does to both sides
    /// cancels out. The mean and the 95% interval (Student's t) are computed on the logarithms, and the rounds are the
    /// sample, not the operations: thousands of operations of one launch are still one launch.
    /// </summary>
    public sealed class PairedComparison
    {
        #region Public-Members

        /// <summary>Group of arms.</summary>
        public string Group { get; set; } = String.Empty;

        /// <summary>What is measured, such as a workload and an arm.</summary>
        public string Subject { get; set; } = String.Empty;

        /// <summary>What it is compared with.</summary>
        public string Reference { get; set; } = String.Empty;

        /// <summary>The figure compared, such as <c>throughput</c> or <c>p99</c>.</summary>
        public string Figure { get; set; } = "throughput";

        /// <summary>Rounds that have both sides without errors.</summary>
        public int Rounds { get; set; } = 0;

        /// <summary>Median of the subject's values.</summary>
        public double SubjectMedian { get; set; } = 0;

        /// <summary>Median of the reference's values.</summary>
        public double ReferenceMedian { get; set; } = 0;

        /// <summary>Geometric mean of the ratios, subject over reference; 0 without a round.</summary>
        public double Ratio { get; set; } = 0;

        /// <summary>Lower end of the 95% interval; null with fewer than two rounds.</summary>
        public double? Low { get; set; } = null;

        /// <summary>Upper end of the 95% interval; null with fewer than two rounds.</summary>
        public double? High { get; set; } = null;

        /// <summary>Half width of the interval in percent; null with fewer than two rounds.</summary>
        public double? HalfWidthPercent { get; set; } = null;

        /// <summary>About how many rounds the scatter seen here needs for a half width of 1 percent; null with fewer than two.</summary>
        public int? RoundsForOnePercent { get; set; } = null;

        #endregion

        #region Private-Members

        // Two-sided 95% quantiles of Student's t for 1 to 30 degrees of freedom.
        private static readonly double[] _T95 =
        {
            12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160, 2.145, 2.131,
            2.120, 2.110, 2.101, 2.093, 2.086, 2.080, 2.074, 2.069, 2.064, 2.060, 2.056, 2.052, 2.048, 2.045, 2.042
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PairedComparison()
        {
        }

        /// <summary>
        /// Compare two lists of positive values; entries with the same index are a pair.
        /// </summary>
        /// <param name="subject">Values of the subject.</param>
        /// <param name="reference">Values of the reference, as many.</param>
        /// <returns>Comparison without names.</returns>
        /// <exception cref="ArgumentException">The lists differ in length or hold a value that is not positive.</exception>
        public static PairedComparison Of(IReadOnlyList<double> subject, IReadOnlyList<double> reference)
        {
            ArgumentNullException.ThrowIfNull(subject);
            ArgumentNullException.ThrowIfNull(reference);
            if (subject.Count != reference.Count) throw new ArgumentException("The lists must have the same length.");
            if (subject.Concat(reference).Any(v => !(v > 0))) throw new ArgumentException("Only positive values can be compared as ratios.");
            PairedComparison result = new PairedComparison { Rounds = subject.Count };
            if (subject.Count == 0) return result;

            List<double> logs = new List<double>();
            for (int i = 0; i < subject.Count; i++) logs.Add(Math.Log(subject[i] / reference[i]));
            double mean = logs.Average();
            result.SubjectMedian = Median(subject);
            result.ReferenceMedian = Median(reference);
            result.Ratio = Math.Exp(mean);
            if (logs.Count < 2) return result;

            double deviation = Math.Sqrt(logs.Sum(v => (v - mean) * (v - mean)) / (logs.Count - 1));
            double half = T95(logs.Count - 1) * deviation / Math.Sqrt(logs.Count);
            result.Low = Math.Exp(mean - half);
            result.High = Math.Exp(mean + half);
            result.HalfWidthPercent = 100 * (Math.Exp(half) - 1);
            int needed = 2;
            while (needed < 100000 && T95(needed - 1) * deviation / Math.Sqrt(needed) > Math.Log(1.01)) needed++;
            result.RoundsForOnePercent = needed;
            return result;
        }

        #endregion

        #region Private-Methods

        private static double Median(IReadOnlyList<double> values)
        {
            List<double> sorted = values.OrderBy(v => v).ToList();
            int middle = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        }

        private static double T95(int degrees)
        {
            // Above the table, the first term of the expansion around the normal quantile is within 0.003.
            return degrees <= _T95.Length ? _T95[degrees - 1] : 1.95996 + 2.3723 / degrees;
        }

        #endregion
    }
}
