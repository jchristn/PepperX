namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// T-ANL-01 to T-ANL-12: analytics histograms, the histogram codec, and the Space-Saving sketch, plus the
    /// analytics settings block. Pure unit cases; no server or database.
    /// </summary>
    public static class AnalyticsHistogramSuite
    {
        #region Private-Members

        private const string SuiteId = "AnalyticsHistogram";
        private const long OneHourUs = 3600L * 1000 * 1000;
        private const double ErrorBound = 1.0 / 32.0;
        private static readonly double[] Percentiles = new double[] { 50, 95, 99, 99.9 };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-ANL-01", "Bucket index and bounds at every power of two, both histograms", () =>
            {
                Check.Equal(560, AnalyticsHistogram.Buckets, "latency bucket count");
                Check.Equal(42, AnalyticsSizeHistogram.Buckets, "size bucket count");

                for (int i = 0; i < AnalyticsHistogram.Buckets; i++)
                {
                    long lower = AnalyticsHistogram.GetBucketLowerBound(i);
                    long upper = AnalyticsHistogram.GetBucketUpperBound(i);
                    Check.True(upper >= lower, "bucket " + i + " bounds ordered");
                    Check.Equal(i, AnalyticsHistogram.GetBucketIndex(lower), "lower bound of bucket " + i);
                    Check.Equal(i, AnalyticsHistogram.GetBucketIndex(upper), "upper bound of bucket " + i);
                    if (i > 0) Check.Equal(AnalyticsHistogram.GetBucketUpperBound(i - 1) + 1, lower, "bucket " + i + " contiguous");
                    if (lower >= 16)
                    {
                        double halfWidth = (upper - lower) / 2.0;
                        Check.True(halfWidth / lower <= ErrorBound, "bucket " + i + " relative half width within 1/32");
                    }
                }

                for (int p = 0; p <= 37; p++)
                {
                    long v = 1L << p;
                    int index = AnalyticsHistogram.GetBucketIndex(v);
                    Check.True(AnalyticsHistogram.GetBucketLowerBound(index) <= v && v <= AnalyticsHistogram.GetBucketUpperBound(index), "2^" + p + " in its bucket");
                    if (p >= 4)
                    {
                        Check.Equal((p - 3) * 16, index, "2^" + p + " starts an octave");
                        Check.Equal(v, AnalyticsHistogram.GetBucketLowerBound(index), "2^" + p + " is a lower bound");
                        Check.Equal(index - 1, AnalyticsHistogram.GetBucketIndex(v - 1), "2^" + p + " - 1 in the previous bucket");
                    }
                    else
                    {
                        Check.Equal((int)v, index, "2^" + p + " linear");
                    }
                }

                for (int i = 0; i < AnalyticsSizeHistogram.Buckets; i++)
                {
                    long lower = AnalyticsSizeHistogram.GetBucketLowerBound(i);
                    long upper = AnalyticsSizeHistogram.GetBucketUpperBound(i);
                    Check.Equal(i, AnalyticsSizeHistogram.GetBucketIndex(lower), "size lower bound of bucket " + i);
                    Check.Equal(i, AnalyticsSizeHistogram.GetBucketIndex(upper), "size upper bound of bucket " + i);
                    if (i > 0) Check.Equal(AnalyticsSizeHistogram.GetBucketUpperBound(i - 1) + 1, lower, "size bucket " + i + " contiguous");
                }
                for (int p = 0; p <= 40; p++)
                {
                    long v = 1L << p;
                    Check.Equal(p + 1, AnalyticsSizeHistogram.GetBucketIndex(v), "size 2^" + p);
                    if (p > 0) Check.Equal(p, AnalyticsSizeHistogram.GetBucketIndex(v - 1), "size 2^" + p + " - 1");
                }
            }));

            cases.Add(Case("T-ANL-02", "Clamps at both ends", () =>
            {
                Check.Equal(0, AnalyticsHistogram.GetBucketIndex(0), "zero");
                Check.Equal(0, AnalyticsHistogram.GetBucketIndex(-5), "negative");
                Check.Equal(0, AnalyticsHistogram.GetBucketIndex(Int64.MinValue), "minimum long");
                Check.Equal(559, AnalyticsHistogram.GetBucketIndex(AnalyticsHistogram.MaxTrackedValue), "largest tracked value");
                Check.Equal(559, AnalyticsHistogram.GetBucketIndex(AnalyticsHistogram.MaxTrackedValue + 1), "just past the range");
                Check.Equal(559, AnalyticsHistogram.GetBucketIndex(Int64.MaxValue), "maximum long");
                Check.Equal(544, AnalyticsHistogram.GetBucketIndex(1L << 37), "2^37 us (38 hours) starts the last octave");

                Check.Equal(0, AnalyticsSizeHistogram.GetBucketIndex(0), "size zero");
                Check.Equal(0, AnalyticsSizeHistogram.GetBucketIndex(-1), "size negative");
                Check.Equal(41, AnalyticsSizeHistogram.GetBucketIndex(1L << 40), "size 2^40");
                Check.Equal(41, AnalyticsSizeHistogram.GetBucketIndex(Int64.MaxValue), "size maximum long");

                AnalyticsHistogram h = new AnalyticsHistogram();
                h.Record(-10);
                h.Record(Int64.MaxValue / 4);
                Check.Equal(1L, h.GetBucketCount(0), "negative recorded as 0");
                Check.Equal(1L, h.GetBucketCount(559), "huge value clamped into the last bucket");
                Check.Equal(Int64.MaxValue / 4, h.Max, "max stays exact past the clamp");
                Check.Equal(h.GetMidpoint(559), h.GetPercentile(100), "p100 of a clamped value reports the last bucket's midpoint");
                Check.Equal(0.0, h.GetPercentile(50), "p50 in bucket 0");
            }));

            cases.Add(Case("T-ANL-03", "Percentiles within 3.2% for uniform samples from 1 us to one hour", () =>
            {
                Random random = new Random(301);
                long[] values = new long[200000];
                for (int i = 0; i < values.Length; i++) values[i] = random.NextInt64(1, OneHourUs + 1);
                CheckPercentiles(values, "uniform");
            }));

            cases.Add(Case("T-ANL-04", "Percentiles within 3.2% for log-normal samples", () =>
            {
                Random random = new Random(302);
                long[] values = new long[200000];
                for (int i = 0; i < values.Length; i++)
                {
                    double v = Math.Exp(Math.Log(2000) + 2.0 * Gaussian(random));
                    values[i] = (long)Math.Clamp(v, 1, OneHourUs);
                }
                CheckPercentiles(values, "log-normal");
            }));

            cases.Add(Case("T-ANL-05", "Percentiles within 3.2% for bimodal samples", () =>
            {
                Random random = new Random(303);
                long[] values = new long[200000];
                for (int i = 0; i < values.Length; i++)
                {
                    double v = random.NextDouble() < 0.9
                        ? 250 + 40 * Gaussian(random)
                        : 80000 + 15000 * Gaussian(random);
                    values[i] = (long)Math.Clamp(v, 1, OneHourUs);
                }
                CheckPercentiles(values, "bimodal");
            }));

            cases.Add(Case("T-ANL-06", "Percentiles within 3.2% for constant samples, and at the extremes", () =>
            {
                long[] constants = new long[] { 1, 15, 16, 17, 999, 12345, 1000000, OneHourUs };
                foreach (long c in constants)
                {
                    long[] values = new long[1000];
                    for (int i = 0; i < values.Length; i++) values[i] = c;
                    CheckPercentiles(values, "constant " + c);
                }

                AnalyticsHistogram empty = new AnalyticsHistogram();
                Check.Equal(0.0, empty.P99, "empty p99");
                Check.Equal(0.0, empty.Average, "empty average");
            }));

            cases.Add(Case("T-ANL-07", "Merge is associative and commutative", () =>
            {
                Random random = new Random(307);
                AnalyticsHistogram a = RandomHistogram(random, 5000);
                AnalyticsHistogram b = RandomHistogram(random, 7000);
                AnalyticsHistogram c = RandomHistogram(random, 3000);

                AnalyticsHistogram ab = a.Clone();
                ab.Merge(b);
                AnalyticsHistogram ba = b.Clone();
                ba.Merge(a);
                Check.True(ab.ContentEquals(ba), "a + b equals b + a");

                AnalyticsHistogram abThenC = ab.Clone();
                abThenC.Merge(c);
                AnalyticsHistogram bc = b.Clone();
                bc.Merge(c);
                AnalyticsHistogram aThenBc = a.Clone();
                aThenBc.Merge(bc);
                Check.True(abThenC.ContentEquals(aThenBc), "(a + b) + c equals a + (b + c)");
                Check.Equal(15000L, abThenC.Count, "merged count");

                AnalyticsSizeHistogram s1 = new AnalyticsSizeHistogram();
                AnalyticsSizeHistogram s2 = new AnalyticsSizeHistogram();
                for (int i = 0; i < 1000; i++)
                {
                    s1.Record(random.NextInt64(0, 1L << 30));
                    s2.Record(random.NextInt64(0, 1L << 20));
                }
                AnalyticsSizeHistogram s12 = s1.Clone();
                s12.Merge(s2);
                AnalyticsSizeHistogram s21 = s2.Clone();
                s21.Merge(s1);
                Check.True(s12.ContentEquals(s21), "size histograms commute");
                Check.Throws<ArgumentException>(() => a.Merge(s1), "different layouts refuse to merge");
            }));

            cases.Add(Case("T-ANL-08", "Merging per-minute histograms equals recording the union", () =>
            {
                Random random = new Random(308);
                AnalyticsHistogram union = new AnalyticsHistogram();
                AnalyticsHistogram hour = new AnalyticsHistogram();
                List<long> all = new List<long>();
                for (int minute = 0; minute < 60; minute++)
                {
                    AnalyticsHistogram m = new AnalyticsHistogram();
                    int n = random.Next(0, 2000);
                    for (int i = 0; i < n; i++)
                    {
                        long v = (long)Math.Exp(random.NextDouble() * Math.Log(OneHourUs));
                        m.Record(v);
                        union.Record(v);
                        all.Add(v);
                    }
                    hour.Merge(m);
                }
                Check.True(hour.ContentEquals(union), "merged minutes equal the union");
                long[] sorted = all.ToArray();
                Array.Sort(sorted);
                foreach (double p in Percentiles)
                {
                    Check.Equal(union.GetPercentile(p), hour.GetPercentile(p), "p" + p + " of the merge equals p" + p + " of the union");
                }
            }));

            cases.Add(Case("T-ANL-09", "Codec round trip: empty, single bucket, maximum counts, and random", () =>
            {
                AnalyticsHistogram empty = new AnalyticsHistogram();
                byte[] encodedEmpty = AnalyticsHistogramCodec.Encode(empty);
                Check.True(AnalyticsHistogramCodec.DecodeHistogram(encodedEmpty).ContentEquals(empty), "empty round trip");
                Check.True(encodedEmpty.Length <= 8, "empty encodes small (" + encodedEmpty.Length + " bytes)");

                AnalyticsHistogram single = new AnalyticsHistogram();
                single.RecordCount(1234, 17);
                Check.True(AnalyticsHistogramCodec.DecodeHistogram(AnalyticsHistogramCodec.Encode(single)).ContentEquals(single), "single bucket round trip");

                AnalyticsHistogram maxCounts = new AnalyticsHistogram();
                maxCounts.RecordCount(0, Int64.MaxValue / 2);
                maxCounts.RecordCount(0, 1);
                Check.True(AnalyticsHistogramCodec.DecodeHistogram(AnalyticsHistogramCodec.Encode(maxCounts)).ContentEquals(maxCounts), "maximum counts round trip");

                AnalyticsHistogram top = new AnalyticsHistogram();
                top.Record(Int64.MaxValue / 1024);
                top.Record(1);
                Check.True(AnalyticsHistogramCodec.DecodeHistogram(AnalyticsHistogramCodec.Encode(top)).ContentEquals(top), "clamped top bucket round trip");

                Random random = new Random(309);
                AnalyticsHistogram busy = RandomHistogram(random, 20000);
                byte[] encodedBusy = AnalyticsHistogramCodec.Encode(busy);
                Check.True(AnalyticsHistogramCodec.DecodeHistogram(encodedBusy).ContentEquals(busy), "random round trip");

                AnalyticsHistogram typical = new AnalyticsHistogram();
                for (int i = 0; i < 600; i++) typical.Record((long)(400 + 120 * Gaussian(random)));
                byte[] encodedTypical = AnalyticsHistogramCodec.Encode(typical);
                Check.True(encodedTypical.Length <= 200, "a typical minute of one series encodes in at most 200 bytes (" + encodedTypical.Length + ")");

                AnalyticsSizeHistogram sizes = new AnalyticsSizeHistogram();
                for (int i = 0; i < 5000; i++) sizes.Record(random.NextInt64(0, 1L << 41));
                sizes.Record(0);
                AnalyticsSizeHistogram decodedSizes = AnalyticsHistogramCodec.DecodeSizeHistogram(AnalyticsHistogramCodec.Encode(sizes));
                Check.True(decodedSizes.ContentEquals(sizes), "size round trip");

                AnalyticsHistogram? viaTry;
                Check.True(AnalyticsHistogramCodec.TryDecodeHistogram(encodedBusy, out viaTry) && viaTry != null && viaTry.ContentEquals(busy), "TryDecode round trip");
            }));

            cases.Add(Case("T-ANL-10", "Codec refuses corrupt input", () =>
            {
                Random random = new Random(310);
                AnalyticsHistogram busy = RandomHistogram(random, 5000);
                byte[] good = AnalyticsHistogramCodec.Encode(busy);
                AnalyticsSizeHistogram sizes = new AnalyticsSizeHistogram();
                sizes.Record(100);
                byte[] sizeBytes = AnalyticsHistogramCodec.Encode(sizes);

                List<byte[]> bad = new List<byte[]>();
                bad.Add(new byte[0]);
                bad.Add(new byte[] { 1 });
                bad.Add(new byte[] { 2, 1, 0, 0, 0 });
                bad.Add(sizeBytes);
                bad.Add(Truncate(good, good.Length - 1));
                bad.Add(Truncate(good, 5));
                bad.Add(Append(good, 0));
                bad.Add(new byte[] { 1, 1, 0, 0, 1, 0, 0 });
                bad.Add(new byte[] { 1, 1, 0, 0, 1, 0xB0, 0x04, 1 });
                bad.Add(new byte[] { 1, 1, 0, 0, 2, 0, 1, 0xFF, 0x7F, 1 });
                bad.Add(new byte[] { 1, 1, 0, 0, 0xB1, 0x04 });
                bad.Add(new byte[] { 1, 1, 5, 5, 0 });
                bad.Add(new byte[] { 1, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F, 0, 0 });
                bad.Add(new byte[] { 1, 1, 0x80, 0x00, 0, 0 });
                bad.Add(new byte[] { 1, 1, 0, 0, 2, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F });

                for (int i = 0; i < bad.Count; i++)
                {
                    byte[] input = bad[i];
                    AnalyticsHistogram? decoded;
                    Check.False(AnalyticsHistogramCodec.TryDecodeHistogram(input, out decoded), "corrupt input " + i + " refused");
                    Check.True(decoded == null, "no histogram for corrupt input " + i);
                    Check.Throws<InvalidDataException>(() => AnalyticsHistogramCodec.DecodeHistogram(input), "corrupt input " + i + " throws");
                }
                Check.Throws<InvalidDataException>(() => AnalyticsHistogramCodec.DecodeSizeHistogram(good), "latency bytes are not a size histogram");

                int refused = 0;
                for (int trial = 0; trial < 2000; trial++)
                {
                    byte[] mutated = (byte[])good.Clone();
                    mutated[random.Next(mutated.Length)] ^= (byte)(1 << random.Next(8));
                    AnalyticsHistogram? decoded;
                    if (!AnalyticsHistogramCodec.TryDecodeHistogram(mutated, out decoded)) refused++;
                }
                Check.True(refused > 0, "random bit flips are refused at least sometimes and never throw");
            }));

            cases.Add(Case("T-ANL-11", "Average and max are exact", () =>
            {
                Random random = new Random(311);
                AnalyticsHistogram h = new AnalyticsHistogram();
                long sum = 0;
                long max = 0;
                for (int i = 0; i < 50000; i++)
                {
                    long v = random.NextInt64(0, OneHourUs);
                    h.Record(v);
                    sum += v;
                    if (v > max) max = v;
                }
                Check.Equal(sum, h.Sum, "sum");
                Check.Equal(max, h.Max, "max");
                Check.Equal((double)sum / 50000, h.Average, "average");

                AnalyticsSizeHistogram s = new AnalyticsSizeHistogram();
                s.Record(3);
                s.Record(1000);
                s.Record(0);
                Check.Equal(1003L, s.Sum, "size sum");
                Check.Equal(1000L, s.Max, "size max");
            }));

            cases.Add(Case("T-ANL-12", "Space-Saving top-K recall above 0.95 for Zipf traffic, and merge keeps the error bound", () =>
            {
                const int Keys = 10000;
                const int K = 10;
                double[] cumulative = ZipfCumulative(Keys, 1.1);
                Random random = new Random(312);

                SpaceSavingSketch whole = new SpaceSavingSketch(64);
                SpaceSavingSketch left = new SpaceSavingSketch(64);
                SpaceSavingSketch right = new SpaceSavingSketch(64);
                long[] truth = new long[Keys];
                int total = 200000;
                for (int i = 0; i < total; i++)
                {
                    int key = SampleZipf(cumulative, random);
                    truth[key]++;
                    byte[] bytes = KeyBytes(key);
                    whole.Offer(bytes);
                    if ((i & 1) == 0) left.Offer(bytes);
                    else right.Offer(bytes);
                }

                HashSet<int> trueTop = TrueTop(truth, K);
                Check.True(Recall(whole.GetTop(K), trueTop) >= 0.95, "single sketch recall");
                CheckBounds(whole, truth, "single sketch");

                left.Merge(right);
                Check.Equal((long)total, left.TotalCount, "merged total");
                Check.True(left.Count <= left.Capacity, "merge keeps capacity");
                Check.True(Recall(left.GetTop(K), trueTop) >= 0.95, "merged sketch recall");
                CheckBounds(left, truth, "merged sketch");

                SpaceSavingSketch small = new SpaceSavingSketch(4);
                small.Offer(Encoding.UTF8.GetBytes("a"), 5);
                small.Offer(Encoding.UTF8.GetBytes("a"));
                small.Offer(new byte[0]);
                List<SpaceSavingEntry> top = small.GetTop(10);
                Check.Equal(2, top.Count, "two keys including the empty key");
                Check.Equal(6L, top[0].EstimatedCount, "count of a");
                Check.Equal(0, top[1].Key.Length, "empty key tracked");
            }));

            cases.Add(Case("Settings", "AnalyticsSettings defaults, clamps, Validate, and Clone", () =>
            {
                AnalyticsSettings s = new AnalyticsSettings();
                Check.True(s.Enabled, "enabled by default");
                Check.True(s.CaptureKeys, "keys captured by default");
                Check.True(s.CaptureClients, "clients captured by default");
                Check.Equal(15, s.FlushIntervalSeconds, "flush interval");
                Check.Equal(60, s.SampleIntervalSeconds, "sample interval");
                Check.Equal(26, s.MinuteRetentionHours, "minute retention");
                Check.Equal(8, s.QuarterHourRetentionDays, "quarter-hour retention");
                Check.Equal(35, s.HourRetentionDays, "hour retention");
                Check.Equal(90, s.SixHourRetentionDays, "six-hour retention");
                Check.Equal(67108864L, s.MemoryMaxBytes, "memory max bytes");
                Check.Equal(2000, s.MaxSeries, "max series");
                Check.Equal(500, s.MaxContainers, "max containers");
                Check.Equal(0, s.RecorderStripes, "stripes automatic");
                Check.Equal(100, s.SlowRequestThresholdMs, "slow threshold");
                Check.Equal(60, s.SlowRequestMaxPerMinute, "slow per minute");
                Check.Equal(7, s.SlowRequestRetentionDays, "slow retention");
                Check.Equal(100, s.KeySampleRate, "key sample rate");
                Check.Equal(32, s.TopKeysPerContainer, "top keys per container");
                Check.Equal(1, s.ExcludePaths.Count, "one exclude path");
                Check.Equal("/v1.0/admin/analytics*", s.ExcludePaths[0], "exclude path");

                s.FlushIntervalSeconds = 1;
                Check.Equal(5, s.FlushIntervalSeconds, "flush interval floor");
                s.FlushIntervalSeconds = 600;
                Check.Equal(60, s.FlushIntervalSeconds, "flush interval ceiling");
                s.MemoryMaxBytes = 1;
                Check.Equal(1048576L, s.MemoryMaxBytes, "memory floor");
                s.MemoryMaxBytes = Int64.MaxValue;
                Check.Equal(4294967296L, s.MemoryMaxBytes, "memory ceiling");
                s.MaxSeries = 5;
                Check.Equal(100, s.MaxSeries, "series floor");
                s.SlowRequestMaxPerMinute = -1;
                Check.Equal(0, s.SlowRequestMaxPerMinute, "slow per minute floor");
                s.RecorderStripes = 3;
                Check.Equal(4, s.RecorderStripes, "stripes rounded up to a power of two");
                s.RecorderStripes = 1000;
                Check.Equal(64, s.RecorderStripes, "stripes ceiling");
                s.RecorderStripes = -4;
                Check.Equal(0, s.RecorderStripes, "negative stripes mean automatic");
                int resolved = s.ResolveRecorderStripes();
                Check.True(resolved >= 1 && resolved <= 8 && (resolved & (resolved - 1)) == 0, "automatic stripes a power of two up to 8");
                s.ExcludePaths = null!;
                Check.Equal(0, s.ExcludePaths.Count, "null exclude paths become empty");

                string? error;
                Check.True(s.Validate(out error), "valid");
                s.ExcludePaths.Add(" ");
                Check.False(s.Validate(out error), "blank exclude path invalid");
                Check.True(error != null && error.Contains("Analytics.ExcludePaths", StringComparison.Ordinal), "error names the field");

                AnalyticsSettings original = new AnalyticsSettings();
                original.Enabled = false;
                original.CaptureKeys = false;
                original.MaxContainers = 777;
                original.KeySampleRate = 9;
                original.RecorderStripes = 16;
                AnalyticsSettings copy = original.Clone();
                Check.False(copy.Enabled, "clone enabled");
                Check.False(copy.CaptureKeys, "clone capture keys");
                Check.Equal(777, copy.MaxContainers, "clone max containers");
                Check.Equal(9, copy.KeySampleRate, "clone sample rate");
                Check.Equal(16, copy.RecorderStripes, "clone stripes");
                copy.ExcludePaths.Add("/x");
                Check.Equal(1, original.ExcludePaths.Count, "clone copies the exclude list");
            }));

            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Analytics histograms, codec, and sketch (T-ANL-01 to 12)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string description, Action body)
        {
            return new TestCaseDescriptor(SuiteId, id, description, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static double CheckPercentiles(long[] values, string label)
        {
            AnalyticsHistogram h = new AnalyticsHistogram();
            foreach (long v in values) h.Record(v);
            long[] sorted = (long[])values.Clone();
            Array.Sort(sorted);
            double worst = 0;
            foreach (double p in Percentiles)
            {
                long rank = (long)Math.Ceiling(p / 100.0 * sorted.Length);
                if (rank < 1) rank = 1;
                long exact = sorted[rank - 1];
                double reported = h.GetPercentile(p);
                double relative = Math.Abs(reported - exact) / exact;
                if (relative > worst) worst = relative;
                Check.True(relative <= 0.032, label + " p" + p + ": exact " + exact + ", reported " + reported + ", error " + relative.ToString("P3"));
            }
            return worst;
        }

        private static double Gaussian(Random random)
        {
            double u1 = 1.0 - random.NextDouble();
            double u2 = random.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
        }

        private static AnalyticsHistogram RandomHistogram(Random random, int n)
        {
            AnalyticsHistogram h = new AnalyticsHistogram();
            for (int i = 0; i < n; i++) h.Record((long)Math.Exp(random.NextDouble() * Math.Log(OneHourUs)));
            return h;
        }

        private static byte[] Truncate(byte[] data, int length)
        {
            byte[] copy = new byte[length];
            Array.Copy(data, copy, length);
            return copy;
        }

        private static byte[] Append(byte[] data, byte extra)
        {
            byte[] copy = new byte[data.Length + 1];
            Array.Copy(data, copy, data.Length);
            copy[data.Length] = extra;
            return copy;
        }

        private static double[] ZipfCumulative(int keys, double exponent)
        {
            double[] cumulative = new double[keys];
            double sum = 0;
            for (int i = 0; i < keys; i++)
            {
                sum += 1.0 / Math.Pow(i + 1, exponent);
                cumulative[i] = sum;
            }
            for (int i = 0; i < keys; i++) cumulative[i] /= sum;
            return cumulative;
        }

        private static int SampleZipf(double[] cumulative, Random random)
        {
            double u = random.NextDouble();
            int index = Array.BinarySearch(cumulative, u);
            if (index < 0) index = ~index;
            if (index >= cumulative.Length) index = cumulative.Length - 1;
            return index;
        }

        private static byte[] KeyBytes(int key)
        {
            return Encoding.UTF8.GetBytes("key:" + key);
        }

        private static HashSet<int> TrueTop(long[] truth, int k)
        {
            int[] order = new int[truth.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => truth[b].CompareTo(truth[a]));
            HashSet<int> top = new HashSet<int>();
            for (int i = 0; i < k; i++) top.Add(order[i]);
            return top;
        }

        private static double Recall(List<SpaceSavingEntry> reported, HashSet<int> trueTop)
        {
            int hits = 0;
            foreach (SpaceSavingEntry e in reported)
            {
                int key = Int32.Parse(Encoding.UTF8.GetString(e.Key).Substring(4));
                if (trueTop.Contains(key)) hits++;
            }
            return (double)hits / trueTop.Count;
        }

        private static void CheckBounds(SpaceSavingSketch sketch, long[] truth, string label)
        {
            long limit = sketch.TotalCount / sketch.Capacity;
            foreach (SpaceSavingEntry e in sketch.GetTop(sketch.Capacity))
            {
                int key = Int32.Parse(Encoding.UTF8.GetString(e.Key).Substring(4));
                long actual = truth[key];
                Check.True(e.EstimatedCount >= actual, label + ": estimate " + e.EstimatedCount + " below true " + actual);
                Check.True(e.EstimatedCount - e.ErrorBound <= actual, label + ": estimate minus error " + (e.EstimatedCount - e.ErrorBound) + " above true " + actual);
                Check.True(e.ErrorBound <= limit, label + ": error bound " + e.ErrorBound + " above N/k " + limit);
            }
        }

        #endregion
    }
}
