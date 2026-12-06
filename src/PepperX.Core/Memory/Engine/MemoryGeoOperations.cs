namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for geospatial indexes (<see cref="IGeoEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// A geo index is a sorted set whose scores are 52-bit geohashes; searches test every member against the shape
    /// with Redis's distance functions, so results match Redis's box-and-neighbors walk.
    /// </summary>
    internal sealed class MemoryGeoOperations
    {
        #region Private-Members

        private static readonly string _CouldNotDecode = "ERR could not decode requested zset member";

        private readonly MemoryEngineCore _Core;
        private readonly MemorySortedSetOperations _SortedSets;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryGeoOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
            _SortedSets = new MemorySortedSetOperations(core);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IGeoEngine.GeoAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> GeoAddAsync(DataTypeContext context, GeoAddRequest request, CancellationToken token)
        {
            SortedSetAddRequest add = new SortedSetAddRequest
            {
                Key = request.Key,
                OnlyIfNew = request.OnlyIfNew,
                OnlyIfExists = request.OnlyIfExists,
                ReturnChanged = request.ReturnChanged
            };

            foreach (GeoPoint point in request.Points)
            {
                ulong bits;
                if (!GeoHash.TryEncode(point.Longitude, point.Latitude, out bits)) throw new CommandException(RedisErrors.Syntax);
                add.Entries.Add(new SortedSetEntry(point.Member, bits));
            }

            SortedSetAddResult added = await _SortedSets.AddAsync(context, add, "geoadd", token).ConfigureAwait(false);
            return new CountResult { Count = added.Count };
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoPositionAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<GeoPositionResult> GeoPositionAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token)
        {
            GeoPositionResult result = new GeoPositionResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Container, request.Key);
                foreach (byte[] m in request.Members)
                {
                    double score;
                    if (value == null || !value.TryGetScore(new ByteKey(m), out score))
                    {
                        result.Positions.Add(null);
                        continue;
                    }

                    double longitude;
                    double latitude;
                    GeoHash.Decode((ulong)score, out longitude, out latitude);
                    result.Positions.Add(new GeoCoordinate { Longitude = longitude, Latitude = latitude });
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoDistanceAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<GeoDistanceResult> GeoDistanceAsync(DataTypeContext context, GeoDistanceRequest request, CancellationToken token)
        {
            GeoDistanceResult result = new GeoDistanceResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Container, request.Key);
                if (value == null) return result;
                double first;
                double second;
                if (!value.TryGetScore(new ByteKey(request.FirstMember), out first)) return result;
                if (!value.TryGetScore(new ByteKey(request.SecondMember), out second)) return result;
                double lon1;
                double lat1;
                double lon2;
                double lat2;
                GeoHash.Decode((ulong)first, out lon1, out lat1);
                GeoHash.Decode((ulong)second, out lon2, out lat2);
                result.Distance = GeoMath.Distance(lon1, lat1, lon2, lat2) / MetersPerUnit(request.Unit);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoHashAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<GeoHashResult> GeoHashAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token)
        {
            GeoHashResult result = new GeoHashResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Container, request.Key);
                foreach (byte[] m in request.Members)
                {
                    double score;
                    if (value != null && value.TryGetScore(new ByteKey(m), out score)) result.Hashes.Add(GeoHash.ToStandardString((ulong)score));
                    else result.Hashes.Add(null);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoSearchAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<GeoSearchResult> GeoSearchAsync(DataTypeContext context, GeoSearchRequest request, CancellationToken token)
        {
            GeoSearchResult result = new GeoSearchResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Container, request.Key);
                if (value == null) return result;
                result.Items = Search(value, request.Query);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoSearchStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> GeoSearchStoreAsync(DataTypeContext context, GeoSearchStoreRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.GetKeys(), token).ConfigureAwait(false))
            {
                MemoryEntry? sourceEntry;
                MemorySortedSetValue? source = _Core.Lookup<MemorySortedSetValue>(container, request.Source, out sourceEntry);
                _Core.Accessed(context, sourceEntry);
                MemorySortedSetValue stored = new MemorySortedSetValue();
                if (source != null)
                {
                    foreach (GeoSearchItem item in Search(source, request.Query))
                    {
                        stored.Set(new ByteKey(item.Member), request.StoreDistance ? item.Distance : item.Hash);
                    }
                }

                result.Count = MemorySortedSetHelpers.Store(_Core, container, request.Destination, stored, "geosearchstore");
                return result;
            }
        }

        #endregion

        #region Private-Methods

        private MemorySortedSetValue? Read(DataTypeContext context, MemoryContainer? container, string key)
        {
            MemoryEntry? entry;
            MemorySortedSetValue? value = _Core.Lookup<MemorySortedSetValue>(container, key, out entry);
            _Core.Accessed(context, entry);
            return value;
        }

        private static List<GeoSearchItem> Search(MemorySortedSetValue value, GeoSearchQuery query)
        {
            double centerLongitude = query.FromLongitude;
            double centerLatitude = query.FromLatitude;
            if (query.FromMember != null)
            {
                double centerScore;
                if (!value.TryGetScore(new ByteKey(query.FromMember), out centerScore)) throw new CommandException(_CouldNotDecode);
                GeoHash.Decode((ulong)centerScore, out centerLongitude, out centerLatitude);
            }

            double perUnit = MetersPerUnit(query.Unit);
            double radiusMeters = query.Radius * perUnit;
            double halfWidth = query.Width * perUnit / 2;
            double halfHeight = query.Height * perUnit / 2;

            // COUNT without ANY implies ascending order (Redis georadiusGeneric).
            SortOrderEnum order = query.Order;
            if (query.Count > 0 && !query.Any && order == SortOrderEnum.None) order = SortOrderEnum.Ascending;

            // Visit members in score (geohash) order so ANY and unordered replies are deterministic.
            List<SkipListEntry> all = new List<SkipListEntry>(checked((int)value.MemberCount));
            value.Index.CopyRange(1, value.MemberCount, false, all);
            List<GeoSearchItem> items = new List<GeoSearchItem>();
            foreach (SkipListEntry pair in all)
            {
                double longitude;
                double latitude;
                GeoHash.Decode((ulong)pair.Score, out longitude, out latitude);
                double meters;
                if (query.Shape == GeoShapeEnum.Radius)
                {
                    meters = GeoMath.Distance(centerLongitude, centerLatitude, longitude, latitude);
                    if (meters > radiusMeters) continue;
                }
                else
                {
                    // Redis geohashGetDistanceIfInRectangle.
                    if (GeoMath.LatitudeDistance(latitude, centerLatitude) > halfHeight) continue;
                    if (GeoMath.Distance(longitude, latitude, centerLongitude, latitude) > halfWidth) continue;
                    meters = GeoMath.Distance(centerLongitude, centerLatitude, longitude, latitude);
                }

                items.Add(new GeoSearchItem
                {
                    Member = pair.Member.Bytes,
                    Distance = meters / perUnit,
                    Hash = (long)pair.Score,
                    Longitude = longitude,
                    Latitude = latitude
                });

                if (query.Any && query.Count > 0 && items.Count >= query.Count) break;
            }

            if (order == SortOrderEnum.Ascending) items.Sort(CompareAscending);
            else if (order == SortOrderEnum.Descending) items.Sort(CompareDescending);

            if (query.Count > 0 && items.Count > query.Count) items.RemoveRange((int)query.Count, items.Count - (int)query.Count);
            return items;
        }

        private static double MetersPerUnit(GeoUnitEnum unit)
        {
            string name = unit == GeoUnitEnum.Kilometers ? "km"
                : unit == GeoUnitEnum.Feet ? "ft"
                : unit == GeoUnitEnum.Miles ? "mi" : "m";
            double perUnit;
            GeoMath.TryGetUnit(name, out perUnit);
            return perUnit;
        }

        private static int CompareAscending(GeoSearchItem a, GeoSearchItem b)
        {
            return a.Distance.CompareTo(b.Distance);
        }

        private static int CompareDescending(GeoSearchItem a, GeoSearchItem b)
        {
            return b.Distance.CompareTo(a.Distance);
        }

        #endregion
    }
}
