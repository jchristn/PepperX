namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Geo operations of the Durable engine. A geo key is a sorted set whose scores are 52-bit geohashes; searches
    /// read the set and apply Redis's exact radius and box tests to every decoded member.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-Geo

        private const string _GeoMemberNotFound = "ERR could not decode requested zset member";

        #endregion

        #region Public-Methods-Geo

        /// <inheritdoc/>
        public Task<CountResult> GeoAddAsync(DataTypeContext context, GeoAddRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                DataTypeContainer container = context.Container;
                PostgresqlSortedSetMethods rows = s.Pg.SortedSets;
                Extent? extent = await s.GetTypedAsync(container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null)
                {
                    if (request.OnlyIfExists) return new CountResult { Count = 0 };
                    extent = await s.CreateAsync(container, request.Key, ValueTypeEnum.SortedSet, null, true, token).ConfigureAwait(false);
                    s.Changed(container, extent, 0, 0, null);
                }

                long added = 0;
                long updated = 0;
                long bytes = 0;
                foreach (GeoPoint point in request.Points)
                {
                    ulong bits;
                    if (!GeoHash.TryEncode(point.Longitude, point.Latitude, out bits)) throw new CommandException(GeoInvalidPair(point));
                    double score = (double)bits;
                    double? current = await rows.GetScoreAsync(s.Connection, s.Transaction, extent.Id, point.Member, token).ConfigureAwait(false);
                    if (current.HasValue)
                    {
                        if (request.OnlyIfNew || current.Value == score) continue;
                        await rows.UpsertAsync(s.Connection, s.Transaction, extent.Id, point.Member, score, token).ConfigureAwait(false);
                        updated++;
                    }
                    else
                    {
                        if (request.OnlyIfExists) continue;
                        await rows.UpsertAsync(s.Connection, s.Transaction, extent.Id, point.Member, score, token).ConfigureAwait(false);
                        added++;
                        bytes += PostgresqlMemberBytes.SortedSetMember(point.Member);
                    }
                }
                if (added > 0 || updated > 0) s.Changed(container, extent, added, bytes, "zadd");
                return new CountResult { Count = added + (request.ReturnChanged ? updated : 0) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<GeoPositionResult> GeoPositionAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                GeoPositionResult result = new GeoPositionResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                foreach (byte[] member in request.Members)
                {
                    double? score = extent == null ? null : await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, member, token).ConfigureAwait(false);
                    if (!score.HasValue)
                    {
                        result.Positions.Add(null);
                        continue;
                    }
                    double longitude;
                    double latitude;
                    GeoHash.Decode(GeoBits(score.Value), out longitude, out latitude);
                    result.Positions.Add(new GeoCoordinate { Longitude = longitude, Latitude = latitude });
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<GeoDistanceResult> GeoDistanceAsync(DataTypeContext context, GeoDistanceRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                GeoDistanceResult result = new GeoDistanceResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null) return result;
                double? first = await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, request.FirstMember, token).ConfigureAwait(false);
                double? second = await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, request.SecondMember, token).ConfigureAwait(false);
                if (!first.HasValue || !second.HasValue) return result;
                double lon1;
                double lat1;
                double lon2;
                double lat2;
                GeoHash.Decode(GeoBits(first.Value), out lon1, out lat1);
                GeoHash.Decode(GeoBits(second.Value), out lon2, out lat2);
                result.Distance = GeoMath.Distance(lon1, lat1, lon2, lat2) / GeoMetersPerUnit(request.Unit);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<GeoHashResult> GeoHashAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                GeoHashResult result = new GeoHashResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                foreach (byte[] member in request.Members)
                {
                    double? score = extent == null ? null : await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, member, token).ConfigureAwait(false);
                    result.Hashes.Add(score.HasValue ? GeoHash.ToStandardString(GeoBits(score.Value)) : null);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<GeoSearchResult> GeoSearchAsync(DataTypeContext context, GeoSearchRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                GeoSearchResult result = new GeoSearchResult();
                result.Items = await GeoSearchCoreAsync(s, context.Container, request.Key, request.Query, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> GeoSearchStoreAsync(DataTypeContext context, GeoSearchStoreRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                List<GeoSearchItem> items = await GeoSearchCoreAsync(s, context.Container, request.Source, request.Query, token).ConfigureAwait(false);
                List<SortedSetEntry> entries = new List<SortedSetEntry>(items.Count);
                foreach (GeoSearchItem item in items) entries.Add(new SortedSetEntry(item.Member, request.StoreDistance ? item.Distance : (double)item.Hash));
                long count = await ZStoreAsync(s, context.Container, request.Destination, entries, "geosearchstore", token).ConfigureAwait(false);
                return new CountResult { Count = count };
            }, token);
        }

        #endregion

        #region Private-Methods-Geo

        /// <summary>
        /// Run a geo search over a sorted set: every member inside the shape, with its distance in the query unit,
        /// ordered and limited as Redis does (<c>COUNT</c> without <c>ANY</c> implies ascending order).
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Source key.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Matches.</returns>
        private static async Task<List<GeoSearchItem>> GeoSearchCoreAsync(PostgresqlEngineSession s, DataTypeContainer container, string key, GeoSearchQuery query, CancellationToken token)
        {
            List<GeoSearchItem> items = new List<GeoSearchItem>();
            Extent? extent = await s.GetTypedAsync(container, key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
            if (extent == null) return items;

            double centreLongitude = query.FromLongitude;
            double centreLatitude = query.FromLatitude;
            if (query.FromMember != null)
            {
                double? centre = await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, query.FromMember, token).ConfigureAwait(false);
                if (!centre.HasValue) throw new CommandException(_GeoMemberNotFound);
                GeoHash.Decode(GeoBits(centre.Value), out centreLongitude, out centreLatitude);
            }

            double factor = GeoMetersPerUnit(query.Unit);
            SortOrderEnum order = query.Order;
            if (order == SortOrderEnum.None && query.Count > 0 && !query.Any) order = SortOrderEnum.Ascending;

            List<SortedSetEntry> all = await s.Pg.SortedSets.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
            foreach (SortedSetEntry e in all)
            {
                double longitude;
                double latitude;
                GeoHash.Decode(GeoBits(e.Score), out longitude, out latitude);
                double meters;
                if (!GeoWithin(query, factor, centreLongitude, centreLatitude, longitude, latitude, out meters)) continue;
                items.Add(new GeoSearchItem
                {
                    Member = e.Member,
                    Distance = meters / factor,
                    Hash = (long)GeoBits(e.Score),
                    Longitude = longitude,
                    Latitude = latitude
                });
                if (query.Any && query.Count > 0 && items.Count >= query.Count) break;
            }

            if (order == SortOrderEnum.Ascending) items.Sort(GeoCompareDistance);
            else if (order == SortOrderEnum.Descending) items.Sort((a, b) => GeoCompareDistance(b, a));
            if (query.Count > 0 && items.Count > query.Count) items.RemoveRange((int)query.Count, items.Count - (int)query.Count);
            return items;
        }

        /// <summary>
        /// Redis's exact shape test: within the radius, or within half the box height in latitude and half the box
        /// width in longitude measured along the point's latitude.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="factor">Meters per unit.</param>
        /// <param name="centreLongitude">Centre longitude.</param>
        /// <param name="centreLatitude">Centre latitude.</param>
        /// <param name="longitude">Point longitude.</param>
        /// <param name="latitude">Point latitude.</param>
        /// <param name="meters">Distance from the centre in meters.</param>
        /// <returns>True when inside.</returns>
        private static bool GeoWithin(GeoSearchQuery query, double factor, double centreLongitude, double centreLatitude, double longitude, double latitude, out double meters)
        {
            meters = 0;
            if (query.Shape == GeoShapeEnum.Box)
            {
                if (GeoMath.LatitudeDistance(latitude, centreLatitude) > query.Height * factor / 2) return false;
                if (GeoMath.Distance(longitude, latitude, centreLongitude, latitude) > query.Width * factor / 2) return false;
                meters = GeoMath.Distance(centreLongitude, centreLatitude, longitude, latitude);
                return true;
            }
            meters = GeoMath.Distance(centreLongitude, centreLatitude, longitude, latitude);
            return meters <= query.Radius * factor;
        }

        private static int GeoCompareDistance(GeoSearchItem a, GeoSearchItem b)
        {
            int c = a.Distance.CompareTo(b.Distance);
            return c != 0 ? c : a.Hash.CompareTo(b.Hash);
        }

        private static ulong GeoBits(double score)
        {
            if (Double.IsNaN(score) || score <= 0) return 0;
            if (score >= 18446744073709551615.0) return UInt64.MaxValue;
            return (ulong)score;
        }

        private static double GeoMetersPerUnit(GeoUnitEnum unit)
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

        private static string GeoInvalidPair(GeoPoint point)
        {
            return "ERR invalid longitude,latitude pair " + point.Longitude.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)
                + "," + point.Latitude.ToString("F6", System.Globalization.CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
