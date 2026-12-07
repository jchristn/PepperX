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
            List<GeoSearchItem> items = new List<GeoSearchItem>();
            int lastProcessed = 0;
            for (int i = 0; i < 9; i++)
            {
                if (boxes[i] == 0 && stepsOf[i] == 0) continue;
                if (lastProcessed != 0 && boxes[i] == boxes[lastProcessed] && stepsOf[i] == stepsOf[lastProcessed]) continue;
                if (items.Count > 0 && limit > 0 && items.Count >= limit) break;
                double min = (double)(boxes[i] << (52 - stepsOf[i] * 2));
                double max = (double)((boxes[i] + 1) << (52 - stepsOf[i] * 2));
                CollectRange(entries, min, max, query, conversion, centerLongitude, centerLatitude, limit, items);
                lastProcessed = i;
            }

            SortOrderEnum order = query.Order;
            if (query.Count > 0 && order == SortOrderEnum.None && !query.Any) order = SortOrderEnum.Ascending;
            if (order != SortOrderEnum.None) items = StableSort(items, order == SortOrderEnum.Descending);
            if (query.Count > 0 && items.Count > query.Count) items.RemoveRange((int)query.Count, items.Count - (int)query.Count);
            foreach (GeoSearchItem item in items) item.Distance /= conversion;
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
            double centerLongitude, double centerLatitude, long limit, List<GeoSearchItem> items)
        {
            // First entry with score >= min. A source that scans by score builds an entry only for a member kept.
            IScoreRangeSource? scores = entries as IScoreRangeSource;
            int lo = 0;
            if (scores != null)
            {
                lo = scores.FirstIndexAtOrAbove(min);
            }
            else
            {
                int hi = entries.Count;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (entries[mid].Score < min) lo = mid + 1;
                    else hi = mid;
                }
            }

            for (int i = lo; i < entries.Count; i++)
            {
                double score = scores != null ? scores.ScoreAt(i) : entries[i].Score;
                if (!(score < max)) break;
                double longitude;
                double latitude;
                Decode(score, out longitude, out latitude);
                double meters;
                if (Within(query, conversion, centerLongitude, centerLatitude, longitude, latitude, out meters))
                {
                    SortedSetEntry e = entries[i];
                    items.Add(new GeoSearchItem
                    {
                        Member = e.Member,
                        Distance = meters,
                        Hash = ScoreToInteger(e.Score),
                        Score = e.Score,
                        Longitude = longitude,
                        Latitude = latitude
                    });
                }
                if (items.Count > 0 && limit > 0 && items.Count >= limit) break;
            }
        }

        private static bool Within(GeoSearchQuery query, double conversion, double centerLongitude, double centerLatitude, double longitude, double latitude, out double meters)
        {
            if (query.Shape == GeoShapeEnum.Radius)
            {
                if (!GeoMath.UsesPlatformMath)
                {
                    // Off glibc the exact distance comes from a slow rounded series, so points clearly outside the
                    // radius are rejected with the platform's functions first (M21: GEOSEARCH on macOS spent 3 ms
                    // per call in the series). The margin is far wider than the two results can differ.
                    double approximate = GeoMath.ApproximateDistance(centerLongitude, centerLatitude, longitude, latitude);
                    if (approximate > query.Radius * conversion * (1 + 1e-9) + 1e-6)
                    {
                        meters = approximate;
                        return false;
                    }
                }
                meters = GeoMath.Distance(centerLongitude, centerLatitude, longitude, latitude);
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

        private static List<GeoSearchItem> StableSort(List<GeoSearchItem> items, bool descending)
        {
            // glibc's qsort is a merge sort for arrays this size, so equal distances keep their found order.
            GeoSearchItem[] array = items.ToArray();
            GeoSearchItem[] scratch = new GeoSearchItem[array.Length];
            MergeSort(array, scratch, 0, array.Length, descending);
            return new List<GeoSearchItem>(array);
        }

        private static void MergeSort(GeoSearchItem[] a, GeoSearchItem[] scratch, int start, int end, bool descending)
        {
            if (end - start < 2) return;
            int mid = start + (end - start) / 2;
            MergeSort(a, scratch, start, mid, descending);
            MergeSort(a, scratch, mid, end, descending);
            int i = start;
            int j = mid;
            int k = start;
            while (i < mid && j < end)
            {
                bool takeRight = descending ? a[j].Distance > a[i].Distance : a[j].Distance < a[i].Distance;
                scratch[k++] = takeRight ? a[j++] : a[i++];
            }
            while (i < mid) scratch[k++] = a[i++];
            while (j < end) scratch[k++] = a[j++];
            Array.Copy(scratch, start, a, start, end - start);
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
