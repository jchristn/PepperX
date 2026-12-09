namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Validates a summary range and turns the per-bucket aggregate rows each provider returns (<c>b</c> bucket index,
    /// <c>c</c> count, <c>s</c> successes, <c>d</c> summed duration) into a <see cref="RequestHistorySummary"/> with
    /// every bucket filled (<c>BACKEND_ARCHITECTURE.md</c>, Summary Response Shape). Thread-safe.
    /// </summary>
    public static class RequestHistorySummaryBuilder
    {
        /// <summary>
        /// Check that a filter names a usable range and return the number of buckets it needs.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>Bucket count, from 1 to <see cref="RequestHistorySummary.MaxBuckets"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="filter"/> is null.</exception>
        /// <exception cref="ArgumentException">The range is missing or not positive.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The range needs more than
        /// <see cref="RequestHistorySummary.MaxBuckets"/> buckets.</exception>
        public static int Validate(RequestHistoryFilter filter)
        {
            ArgumentNullException.ThrowIfNull(filter);
            if (filter.FromUtc == null || filter.ToUtc == null) throw new ArgumentException("A summary needs fromUtc and toUtc.", nameof(filter));
            DateTime from = Utc(filter.FromUtc.Value);
            DateTime to = Utc(filter.ToUtc.Value);
            if (to <= from) throw new ArgumentException("toUtc must be later than fromUtc.", nameof(filter));
            double buckets = Math.Ceiling((to - from).TotalMinutes / filter.BucketMinutes);
            if (buckets > RequestHistorySummary.MaxBuckets)
            {
                throw new ArgumentOutOfRangeException(nameof(filter), "The range needs " + buckets.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " buckets of " + filter.BucketMinutes + " minutes; at most " + RequestHistorySummary.MaxBuckets + " are allowed.");
            }

            return Math.Max(1, (int)buckets);
        }

        /// <summary>
        /// Bucket width in milliseconds, the <c>@bucketms</c> parameter of every provider's summary statement.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>Width in milliseconds.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="filter"/> is null.</exception>
        public static long BucketMilliseconds(RequestHistoryFilter filter)
        {
            ArgumentNullException.ThrowIfNull(filter);
            return (long)filter.BucketMinutes * 60000L;
        }

        /// <summary>
        /// Build the summary from aggregate rows, filling empty buckets.
        /// </summary>
        /// <param name="filter">The validated filter.</param>
        /// <param name="bucketCount">Result of <see cref="Validate"/>.</param>
        /// <param name="rows">Aggregate rows.</param>
        /// <returns>The summary. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static RequestHistorySummary Build(RequestHistoryFilter filter, int bucketCount, DataTable rows)
        {
            ArgumentNullException.ThrowIfNull(filter);
            ArgumentNullException.ThrowIfNull(rows);
            DateTime from = Utc(filter.FromUtc!.Value);
            DateTime to = Utc(filter.ToUtc!.Value);
            long[] counts = new long[bucketCount];
            long[] successes = new long[bucketCount];
            double[] durations = new double[bucketCount];
            foreach (DataRow row in rows.Rows)
            {
                long index = RowReader.GetInt64(row, "b");
                if (index < 0) index = 0;
                if (index >= bucketCount) index = bucketCount - 1;
                counts[index] += RowReader.GetInt64(row, "c");
                successes[index] += RowReader.GetInt64(row, "s");
                durations[index] += RowReader.GetDouble(row, "d");
            }

            RequestHistorySummary summary = new RequestHistorySummary();
            List<RequestHistoryBucket> buckets = new List<RequestHistoryBucket>(bucketCount);
            double totalDuration = 0;
            for (int i = 0; i < bucketCount; i++)
            {
                RequestHistoryBucket bucket = new RequestHistoryBucket();
                bucket.BucketStartUtc = from.AddMinutes((double)i * filter.BucketMinutes);
                DateTime end = from.AddMinutes((double)(i + 1) * filter.BucketMinutes);
                bucket.BucketEndUtc = end > to ? to : end;
                bucket.SuccessCount = successes[i];
                bucket.FailureCount = counts[i] - successes[i];
                bucket.AverageDurationMs = counts[i] > 0 ? durations[i] / counts[i] : 0;
                buckets.Add(bucket);
                summary.TotalCount += counts[i];
                summary.TotalSuccess += successes[i];
                totalDuration += durations[i];
            }

            summary.TotalFailure = summary.TotalCount - summary.TotalSuccess;
            summary.AverageDurationMs = summary.TotalCount > 0 ? totalDuration / summary.TotalCount : 0;
            summary.Buckets = buckets;
            return summary;
        }

        private static DateTime Utc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }
    }
}
