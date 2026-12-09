namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Redis's geo search (<c>georadiusGeneric</c>), shared by both engines so the members found, their order, and
    /// what <c>ANY</c> stops at all match Redis: the covering geohash box and its eight neighbours from
    /// <c>geohashCalculateAreasByShapeWGS84</c> (with its step estimate, bounding box, step decrease, and excluded
    /// neighbours), visited centre, N, S, E, W, NE, NW, SE, SW, each as a score range in score order, then a stable
    /// sort by distance when an order is asked for (or implied by <c>COUNT</c> without <c>ANY</c>). Like Redis, a
    /// member outside the nine boxes is not found even when it is inside the shape.
    /// </summary>
    public static class GeoSearch
    {
        #region Private-Members

        private static readonly double _MercatorMax = 20037726.37;
        private static readonly double _DegToRad = Math.PI / 180.0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A sorted-set score as Redis's <c>(uint64_t)</c> cast compiles on x86-64 (the pinned Redis): truncation for
        /// scores below 2^63 (a negative score wraps), the high-bit path above, and 2^63 for NaN and scores out of
        /// range below.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <returns>Geohash bits.</returns>
        public static ulong ScoreToBits(double score)
        {
            const double TwoPow63 = 9223372036854775808.0;
            if (Double.IsNaN(score)) return 0x8000000000000000UL;
            if (score < TwoPow63)
            {
                if (score < -TwoPow63) return 0x8000000000000000UL;
                return unchecked((ulong)(long)score);
            }
            double high = score - TwoPow63;
            if (high >= TwoPow63) return 0;
            return unchecked((ulong)(long)high) ^ 0x8000000000000000UL;
        }

        /// <summary>
        /// A sorted-set score as Redis's <c>(long long)</c> cast on x86-64 (the <c>WITHHASH</c> reply): truncation,
        /// and <see cref="Int64.MinValue"/> for NaN and scores out of range.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <returns>Integer.</returns>
        public static long ScoreToInteger(double score)
        {
            if (Double.IsNaN(score) || score >= 9223372036854775808.0 || score < -9223372036854775808.0) return Int64.MinValue;
            return (long)score;
        }

        /// <summary>
        /// Decode a member's score to its coordinates, as Redis does.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <param name="longitude">Longitude.</param>
        /// <param name="latitude">Latitude.</param>
        public static void Decode(double score, out double longitude, out double latitude)
        {
            GeoHash.Decode(ScoreToBits(score), out longitude, out latitude);
        }

        /// <summary>
        /// Run a search over a sorted set's entries.
        /// </summary>
        /// <param name="entries">Every entry of the sorted set, in Redis order (score, then member bytes).</param>
        /// <param name="query">Query.</param>
        /// <param name="centerLongitude">Centre longitude (the decoded member for <c>FROMMEMBER</c>).</param>
        /// <param name="centerLatitude">Centre latitude.</param>
        /// <returns>The items Redis would reply with or store, in its order, already cut to <c>COUNT</c>.</returns>
        public static List<GeoSearchItem> Run(IReadOnlyList<SortedSetEntry> entries, GeoSearchQuery query, double centerLongitude, double centerLatitude)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            if (query == null) throw new ArgumentNullException(nameof(query));

            double conversion = MetersPerUnit(query.Unit);
            bool circular = query.Shape == GeoShapeEnum.Radius;
            long limit = query.Any ? query.Count : 0;

            // geohashBoundingBox.
            double height = conversion * (circular ? query.Radius : query.Height / 2);
            double width = conversion * (circular ? query.Radius : query.Width / 2);
            double latDelta = RadToDeg(height / GeoMath.EarthRadiusMeters);
            double longDeltaTop = RadToDeg(width / GeoMath.EarthRadiusMeters / GeoMath.Cos(DegToRad(centerLatitude + latDelta)));
            double longDeltaBottom = RadToDeg(width / GeoMath.EarthRadiusMeters / GeoMath.Cos(DegToRad(centerLatitude - latDelta)));
            bool southern = centerLatitude < 0;
            double minLon = southern ? centerLongitude - longDeltaBottom : centerLongitude - longDeltaTop;
            double maxLon = southern ? centerLongitude + longDeltaBottom : centerLongitude + longDeltaTop;
            double minLat = centerLatitude - latDelta;
            double maxLat = centerLatitude + latDelta;

            // geohashCalculateAreasByShapeWGS84.
            double radiusMeters = circular ? query.Radius : Math.Sqrt((query.Width / 2) * (query.Width / 2) + (query.Height / 2) * (query.Height / 2));
            radiusMeters *= conversion;
            int steps = EstimateSteps(radiusMeters, centerLatitude);

            ulong[] boxes = new ulong[9];
            int[] stepsOf = new int[9];
            Areas(centerLongitude, centerLatitude, steps, boxes, stepsOf);
            if (steps > 1 && NeedsDecrease(boxes, steps, minLon, maxLon, minLat, maxLat))
            {
                steps--;
                Areas(centerLongitude, centerLatitude, steps, boxes, stepsOf);
            }

            if (steps >= 2)
            {
                double aLonMin;
                double aLonMax;
                double aLatMin;
                double aLatMax;
                GeoHash.DecodeArea(boxes[0], steps, GeoHash.LongMin, GeoHash.LongMax, GeoHash.LatMin, GeoHash.LatMax, out aLonMin, out aLonMax, out aLatMin, out aLatMax);
                if (aLatMin < minLat) Zero(boxes, stepsOf, Directions.South, Directions.SouthWest, Directions.SouthEast);
                if (aLatMax > maxLat) Zero(boxes, stepsOf, Directions.North, Directions.NorthEast, Directions.NorthWest);
                if (aLonMin < minLon) Zero(boxes, stepsOf, Directions.West, Directions.SouthWest, Directions.NorthWest);
                if (aLonMax > maxLon) Zero(boxes, stepsOf, Directions.East, Directions.SouthEast, Directions.NorthEast);
            }

            // membersOfAllNeighbors.
            RadiusBounds bounds = circular ? RadiusBounds.For(query.Radius * conversion, centerLatitude) : RadiusBounds.None;
            List<GeoSearchItem> items = new List<GeoSearchItem>();
            int lastProcessed = 0;
            for (int i = 0; i < 9; i++)
            {
                if (boxes[i] == 0 && stepsOf[i] == 0) continue;
                if (lastProcessed != 0 && boxes[i] == boxes[lastProcessed] && stepsOf[i] == stepsOf[lastProcessed]) continue;
                if (items.Count > 0 && limit > 0 && items.Count >= limit) break;
                double min = (double)(boxes[i] << (52 - stepsOf[i] * 2));
                double max = (double)((boxes[i] + 1) << (52 - stepsOf[i] * 2));
                CollectRange(entries, min, max, query, conversion, bounds, centerLongitude, centerLatitude, limit, items);
                lastProcessed = i;
            }

            SortOrderEnum order = query.Order;
            if (query.Count > 0 && order == SortOrderEnum.None && !query.Any) order = SortOrderEnum.Ascending;
            DistanceOrder distances = new DistanceOrder(centerLongitude, centerLatitude, circular ? query.Radius * conversion : 0, order == SortOrderEnum.Descending);
            if (order != SortOrderEnum.None) items = Sort(items, query.Count, distances);
            if (query.Count > 0 && items.Count > query.Count) items.RemoveRange((int)query.Count, items.Count - (int)query.Count);
            foreach (GeoSearchItem item in items)
            {
                distances.MakeExact(item);
                item.Distance /= conversion;
            }
            return items;
        }

        /// <summary>
        /// Meters per unit, as Redis's <c>extractUnitOrReply</c>.
        /// </summary>
        /// <param name="unit">Unit.</param>
        /// <returns>Meters per unit.</returns>
        public static double MetersPerUnit(GeoUnitEnum unit)
        {
            switch (unit)
            {
                case GeoUnitEnum.Kilometers:
                    return 1000;
                case GeoUnitEnum.Feet:
                    return 0.3048;
                case GeoUnitEnum.Miles:
                    return 1609.34;
                default:
                    return 1;
            }
        }

        #endregion

        #region Private-Methods

        private static double DegToRad(double degrees)
        {
            return degrees * _DegToRad;
        }

        private static double RadToDeg(double radians)
        {
            return radians / _DegToRad;
        }

        private static int EstimateSteps(double rangeMeters, double latitude)
        {
            if (rangeMeters == 0) return 26;
            int step = 1;
            while (rangeMeters < _MercatorMax)
            {
                rangeMeters *= 2;
                step++;
            }
            step -= 2;
            if (latitude > 66 || latitude < -66)
            {
                step--;
                if (latitude > 80 || latitude < -80) step--;
            }
            if (step < 1) step = 1;
            if (step > 26) step = 26;
            return step;
        }

        private static void Areas(double longitude, double latitude, int steps, ulong[] boxes, int[] stepsOf)
        {
            ulong hash;
            if (!GeoHash.TryEncode(GeoHash.LongMin, GeoHash.LongMax, GeoHash.LatMin, GeoHash.LatMax, longitude, latitude, steps, out hash)) hash = 0;
            boxes[Directions.Center] = hash;
            boxes[Directions.North] = MoveY(hash, steps, 1);
            boxes[Directions.South] = MoveY(hash, steps, -1);
            boxes[Directions.East] = MoveX(hash, steps, 1);
            boxes[Directions.West] = MoveX(hash, steps, -1);
            boxes[Directions.NorthEast] = MoveY(MoveX(hash, steps, 1), steps, 1);
            boxes[Directions.NorthWest] = MoveY(MoveX(hash, steps, -1), steps, 1);
            boxes[Directions.SouthEast] = MoveY(MoveX(hash, steps, 1), steps, -1);
            boxes[Directions.SouthWest] = MoveY(MoveX(hash, steps, -1), steps, -1);
            for (int i = 0; i < 9; i++) stepsOf[i] = steps;
        }

        private static bool NeedsDecrease(ulong[] boxes, int steps, double minLon, double maxLon, double minLat, double maxLat)
        {
            double lonMin;
            double lonMax;
            double latMin;
            double latMax;
            bool decrease = false;
            GeoHash.DecodeArea(boxes[Directions.North], steps, GeoHash.LongMin, GeoHash.LongMax, GeoHash.LatMin, GeoHash.LatMax, out lonMin, out lonMax, out latMin, out latMax);
            if (latMax < maxLat) decrease = true;
            GeoHash.DecodeArea(boxes[Directions.South], steps, GeoHash.LongMin, GeoHash.LongMax, GeoHash.LatMin, GeoHash.LatMax, out lonMin, out lonMax, out latMin, out latMax);
            if (latMin > minLat) decrease = true;
            GeoHash.DecodeArea(boxes[Directions.East], steps, GeoHash.LongMin, GeoHash.LongMax, GeoHash.LatMin, GeoHash.LatMax, out lonMin, out lonMax, out latMin, out latMax);
            if (lonMax < maxLon) decrease = true;
            GeoHash.DecodeArea(boxes[Directions.West], steps, GeoHash.LongMin, GeoHash.LongMax, GeoHash.LatMin, GeoHash.LatMax, out lonMin, out lonMax, out latMin, out latMax);
            if (lonMin > minLon) decrease = true;
            return decrease;
        }

        private static void Zero(ulong[] boxes, int[] stepsOf, int a, int b, int c)
        {
            boxes[a] = 0;
            stepsOf[a] = 0;
            boxes[b] = 0;
            stepsOf[b] = 0;
            boxes[c] = 0;
            stepsOf[c] = 0;
        }

        private static ulong MoveX(ulong bits, int step, int direction)
        {
            ulong x = bits & 0xaaaaaaaaaaaaaaaaUL;
            ulong y = bits & 0x5555555555555555UL;
            ulong zz = 0x5555555555555555UL >> (64 - step * 2);
            if (direction > 0)
            {
                x = x + (zz + 1);
            }
            else
            {
                x = x | zz;
                x = x - (zz + 1);
            }
            x &= 0xaaaaaaaaaaaaaaaaUL >> (64 - step * 2);
            return x | y;
        }

        private static ulong MoveY(ulong bits, int step, int direction)
        {
            ulong x = bits & 0xaaaaaaaaaaaaaaaaUL;
            ulong y = bits & 0x5555555555555555UL;
            ulong zz = 0xaaaaaaaaaaaaaaaaUL >> (64 - step * 2);
            if (direction > 0)
            {
                y = y + (zz + 1);
            }
            else
            {
                y = y | zz;
                y = y - (zz + 1);
            }
            y &= 0x5555555555555555UL >> (64 - step * 2);
            return x | y;
        }

        private static void CollectRange(IReadOnlyList<SortedSetEntry> entries, double min, double max, GeoSearchQuery query, double conversion,
            RadiusBounds bounds, double centerLongitude, double centerLatitude, long limit, List<GeoSearchItem> items)
        {
            // One element: false ends the range (score past the box, or COUNT ... ANY reached).
            bool Visit(double score, byte[] member)
            {
                if (!(score < max)) return false;
                double longitude;
                double latitude;
                Decode(score, out longitude, out latitude);
                double meters;
                bool approximate;
                if (!bounds.Outside(centerLongitude, centerLatitude, longitude, latitude)
                    && Within(query, conversion, bounds.CenterCos, centerLongitude, centerLatitude, longitude, latitude, out meters, out approximate))
                {
                    items.Add(new GeoSearchItem
                    {
                        Member = member,
                        Distance = meters,
                        Approximate = approximate,
                        Hash = ScoreToInteger(score),
                        Score = score,
                        Longitude = longitude,
                        Latitude = latitude
                    });
                }
                return !(items.Count > 0 && limit > 0 && items.Count >= limit);
            }

            // A source that scans by score (a skip list) is walked in place; a plain list is binary-searched.
            IScoreRangeSource? scores = entries as IScoreRangeSource;
            if (scores != null)
            {
                scores.Scan(min, Visit);
                return;
            }

            int lo = 0;
            int hi = entries.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (entries[mid].Score < min) lo = mid + 1;
                else hi = mid;
            }
            for (int i = lo; i < entries.Count; i++)
            {
                SortedSetEntry e = entries[i];
                if (!Visit(e.Score, e.Member)) break;
            }
        }

        /// <summary>
        /// Trigonometry-free bounds that reject a point only when it is certainly outside a radius, so the exact
        /// distance (and its rounding) still decides every point that could be inside. On a sphere the haversine
        /// gives d >= R |dLat|, and sin(d / 2R) >= cos(maxLat) sin(|dLon| / 2) where maxLat is the most poleward
        /// latitude of any point within the radius. The geohash boxes scan several times the circle's area, so
        /// most candidates stop here (geo-search: about six candidates scanned per point inside).
        /// </summary>
        private readonly struct RadiusBounds
        {
            internal static readonly RadiusBounds None = new RadiusBounds(Double.PositiveInfinity, Double.PositiveInfinity, Double.NaN);

            /// <summary>cos(centre latitude) for the exact distance, or NaN.</summary>
            internal readonly double CenterCos;

            private readonly double _MaxLatDegrees;
            private readonly double _MaxLonDegrees;

            private RadiusBounds(double maxLatDegrees, double maxLonDegrees, double centerCos)
            {
                CenterCos = centerCos;
                _MaxLatDegrees = maxLatDegrees;
                _MaxLonDegrees = maxLonDegrees;
            }

            internal static RadiusBounds For(double radiusMeters, double centerLatitude)
            {
                // A relative margin far wider than any rounding difference between distance implementations.
                const double margin = 1e-7;
                double latRadians = radiusMeters / GeoMath.EarthRadiusMeters;
                double maxLat = RadToDeg(latRadians) * (1 + margin) + 1e-9;
                double poleward = DegToRad(Math.Abs(centerLatitude) + maxLat);
                double maxLon = Double.PositiveInfinity;
                if (poleward < DegToRad(89.0))
                {
                    double s = Math.Sin(latRadians / 2) / Math.Cos(poleward);
                    if (s < 1) maxLon = RadToDeg(2 * Math.Asin(s)) * (1 + margin) + 1e-9;
                }
                return new RadiusBounds(maxLat, maxLon, GeoMath.CosLatitude(centerLatitude));
            }

            internal bool Outside(double centerLongitude, double centerLatitude, double longitude, double latitude)
            {
                if (Math.Abs(latitude - centerLatitude) > _MaxLatDegrees) return true;
                double dLon = Math.Abs(longitude - centerLongitude);
                if (dLon > 180) dLon = 360 - dLon;
                return dLon > _MaxLonDegrees;
            }
        }

        private static bool Within(GeoSearchQuery query, double conversion, double centerCos, double centerLongitude, double centerLatitude, double longitude, double latitude, out double meters, out bool approximate)
        {
            approximate = false;
            if (query.Shape == GeoShapeEnum.Radius)
            {
                if (!GeoMath.UsesPlatformMath)
                {
                    // Off glibc the exact distance comes from a slow rounded series, so points clearly outside the
                    // radius are rejected with the platform's functions first (M21: GEOSEARCH on macOS spent 3 ms
                    // per call in the series). The margin is far wider than the two results can differ.
                    double estimate = GeoMath.ApproximateDistance(centerLongitude, centerLatitude, longitude, latitude);
                    double radiusMeters = query.Radius * conversion;
                    if (estimate > radiusMeters * (1 + 1e-9) + 1e-6)
                    {
                        meters = estimate;
                        return false;
                    }

                    // Clearly inside: keep the estimate. DistanceOrder makes it exact only where a comparison or the
                    // reply needs it.
                    if (estimate < radiusMeters * (1 - 1e-9) - 1e-6)
                    {
                        meters = estimate;
                        approximate = true;
                        return true;
                    }
                }
                meters = GeoMath.Distance(centerLongitude, centerLatitude, centerCos, longitude, latitude);
                return !(meters > query.Radius * conversion);
            }

            // geohashGetDistanceIfInRectangle.
            meters = 0;
            double heightMeters = query.Height * conversion;
            double widthMeters = query.Width * conversion;
            if (GeoMath.LatitudeDistance(latitude, centerLatitude) > heightMeters / 2) return false;
            if (GeoMath.Distance(longitude, latitude, centerLongitude, latitude) > widthMeters / 2) return false;
            meters = GeoMath.Distance(centerLongitude, centerLatitude, longitude, latitude);
            return true;
        }

        /// <summary>
        /// Sort as Redis's georadiusGeneric does: glibc qsort (a merge sort for arrays this size, so equal distances
        /// keep their found order) when every item is returned, otherwise Redis's pqsort, a partial quicksort that
        /// orders only the first COUNT positions and does not keep ties in found order.
        /// </summary>
        private static List<GeoSearchItem> Sort(List<GeoSearchItem> items, long count, DistanceOrder order)
        {
            GeoSearchItem[] array = items.ToArray();
            int n = array.Length;
            int returned = count == 0 || n < count ? n : (int)count;
            if (returned == n) MergeSort(array, new GeoSearchItem[n], 0, n, order.Compare);
            else PartialSort(array, 0, n, order.Compare, 0, returned - 1);
            return new List<GeoSearchItem>(array);
        }

        // glibc msort_with_tmp: n1 = n / 2 first, then n - n1; a tie takes the left item.
        private static void MergeSort(GeoSearchItem[] a, GeoSearchItem[] scratch, int start, int end, Comparison<GeoSearchItem> cmp)
        {
            if (end - start < 2) return;
            int mid = start + (end - start) / 2;
            MergeSort(a, scratch, start, mid, cmp);
            MergeSort(a, scratch, mid, end, cmp);
            int i = start;
            int j = mid;
            int k = start;
            while (i < mid && j < end)
            {
                scratch[k++] = cmp(a[i], a[j]) <= 0 ? a[i++] : a[j++];
            }
            while (i < mid) scratch[k++] = a[i++];
            while (j < end) scratch[k++] = a[j++];
            Array.Copy(scratch, start, a, start, end - start);
        }

        /// <summary>
        /// Redis's pqsort.c (_pqsort, from NetBSD qsort) over element indices: sorts <paramref name="a"/> from
        /// <paramref name="lo"/> for <paramref name="n"/> items so that positions <paramref name="left"/> to
        /// <paramref name="right"/> hold what a full sort would put there. Kept step for step, swaps included,
        /// because the order it leaves equal items in is part of the reply.
        /// </summary>
        private static void PartialSort(GeoSearchItem[] a, int lo, int n, Comparison<GeoSearchItem> cmp, int left, int right)
        {
            while (true)
            {
                if (n < 7)
                {
                    for (int pm = lo + 1; pm < lo + n; pm++)
                    {
                        for (int pl = pm; pl > lo && cmp(a[pl - 1], a[pl]) > 0; pl--) Swap(a, pl, pl - 1);
                    }
                    return;
                }

                int mid = lo + n / 2;
                if (n > 7)
                {
                    int first = lo;
                    int last = lo + n - 1;
                    if (n > 40)
                    {
                        int d = n / 8;
                        first = Median3(a, first, first + d, first + 2 * d, cmp);
                        mid = Median3(a, mid - d, mid, mid + d, cmp);
                        last = Median3(a, last - 2 * d, last - d, last, cmp);
                    }
                    mid = Median3(a, first, mid, last, cmp);
                }
                Swap(a, lo, mid);

                int pa = lo + 1;
                int pb = lo + 1;
                int pc = lo + n - 1;
                int pd = lo + n - 1;
                while (true)
                {
                    int c;
                    while (pb <= pc && (c = cmp(a[pb], a[lo])) <= 0)
                    {
                        if (c == 0)
                        {
                            Swap(a, pa, pb);
                            pa++;
                        }
                        pb++;
                    }
                    while (pb <= pc && (c = cmp(a[pc], a[lo])) >= 0)
                    {
                        if (c == 0)
                        {
                            Swap(a, pc, pd);
                            pd--;
                        }
                        pc--;
                    }
                    if (pb > pc) break;
                    Swap(a, pb, pc);
                    pb++;
                    pc--;
                }

                int end = lo + n;
                int r = Math.Min(pa - lo, pb - pa);
                VectorSwap(a, lo, pb - r, r);
                r = Math.Min(pd - pc, end - pd - 1);
                VectorSwap(a, pb, end - r, r);

                if ((r = pb - pa) > 1 && Overlaps(lo, r, left, right)) PartialSort(a, lo, r, cmp, left, right);
                if ((r = pd - pc) > 1)
                {
                    // Iterate rather than recurse, as pqsort.c does.
                    lo = end - r;
                    n = r;
                    if (Overlaps(lo, n, left, right)) continue;
                }
                return;
            }
        }

        // pqsort.c recurses into a part unless the whole requested range lies before it or after it.
        private static bool Overlaps(int lo, int n, int left, int right)
        {
            return !((left < lo && right < lo) || (left >= lo + n && right >= lo + n));
        }

        private static int Median3(GeoSearchItem[] a, int x, int y, int z, Comparison<GeoSearchItem> cmp)
        {
            return cmp(a[x], a[y]) < 0
                ? (cmp(a[y], a[z]) < 0 ? y : (cmp(a[x], a[z]) < 0 ? z : x))
                : (cmp(a[y], a[z]) > 0 ? y : (cmp(a[x], a[z]) < 0 ? x : z));
        }

        private static void Swap(GeoSearchItem[] a, int x, int y)
        {
            GeoSearchItem t = a[x];
            a[x] = a[y];
            a[y] = t;
        }

        private static void VectorSwap(GeoSearchItem[] a, int x, int y, int n)
        {
            for (int i = 0; i < n; i++) Swap(a, x + i, y + i);
        }

        /// <summary>
        /// Redis's sort_gp_asc and sort_gp_desc over items whose distance may still be an estimate (off glibc, see
        /// <c>Within</c>). Two estimates further apart than twice the estimate error compare as their exact
        /// distances would; closer ones (in practice, equal coordinates) are made exact first. Every comparison
        /// therefore matches Redis, and the sorts run exactly as they would on exact distances.
        /// </summary>
        private sealed class DistanceOrder
        {
            private readonly double _CenterLongitude;
            private readonly double _CenterLatitude;
            private readonly double _CenterCos;
            private readonly double _Error;
            private readonly bool _Descending;

            internal DistanceOrder(double centerLongitude, double centerLatitude, double radiusMeters, bool descending)
            {
                _CenterLongitude = centerLongitude;
                _CenterLatitude = centerLatitude;
                _CenterCos = GeoMath.CosLatitude(centerLatitude);
                _Error = 2 * (radiusMeters * 1e-9 + 1e-6);
                _Descending = descending;
            }

            internal int Compare(GeoSearchItem a, GeoSearchItem b)
            {
                if ((a.Approximate || b.Approximate) && Math.Abs(a.Distance - b.Distance) <= _Error)
                {
                    MakeExact(a);
                    MakeExact(b);
                }
                int c = a.Distance > b.Distance ? 1 : a.Distance == b.Distance ? 0 : -1;
                return _Descending ? -c : c;
            }

            internal void MakeExact(GeoSearchItem item)
            {
                if (!item.Approximate) return;
                item.Distance = GeoMath.Distance(_CenterLongitude, _CenterLatitude, _CenterCos, item.Longitude, item.Latitude);
                item.Approximate = false;
            }
        }

        #endregion

        #region Private-Classes

        private static class Directions
        {
            internal const int Center = 0;
            internal const int North = 1;
            internal const int South = 2;
            internal const int East = 3;
            internal const int West = 4;
            internal const int NorthEast = 5;
            internal const int NorthWest = 6;
            internal const int SouthEast = 7;
            internal const int SouthWest = 8;
        }

        #endregion
    }
}
