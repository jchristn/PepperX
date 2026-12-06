namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the geospatial commands (<c>GEOADD</c>, <c>GEOPOS</c>, <c>GEODIST</c>, <c>GEOHASH</c>,
    /// <c>GEOSEARCH</c>, <c>GEOSEARCHSTORE</c>, <c>GEORADIUS</c>, <c>GEORADIUSBYMEMBER</c> and their <c>_RO</c>
    /// forms) into requests, with Redis's argument errors in Redis's order. <c>GEORADIUS</c> and
    /// <c>GEORADIUSBYMEMBER</c> with <c>STORE</c> or <c>STOREDIST</c> parse to a <see cref="GeoSearchStoreRequest"/>,
    /// otherwise to a <see cref="GeoSearchRequest"/>. A centre member that cannot be decoded (<c>ERR could not
    /// decode requested zset member</c>) is the engine's error.
    /// </summary>
    public static class GeoCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("GEOADD", -5, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseAdd),
            new DataTypeCommandSpec("GEOPOS", -2, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.ReadOnly, ParsePosition),
            new DataTypeCommandSpec("GEODIST", -4, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.ReadOnly, ParseDistance),
            new DataTypeCommandSpec("GEOHASH", -2, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.ReadOnly, ParseHash),
            new DataTypeCommandSpec("GEOSEARCH", -7, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.ReadOnly, ParseSearch),
            new DataTypeCommandSpec("GEOSEARCHSTORE", -8, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseSearch),
            new DataTypeCommandSpec("GEORADIUS", -6, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.MovableKeys, ParseSearch),
            new DataTypeCommandSpec("GEORADIUSBYMEMBER", -5, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.MovableKeys, ParseSearch),
            new DataTypeCommandSpec("GEORADIUS_RO", -6, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.ReadOnly, ParseSearch),
            new DataTypeCommandSpec("GEORADIUSBYMEMBER_RO", -5, DataTypeFamilyEnum.Geo, DataTypeCommandFlagsEnum.ReadOnly, ParseSearch)
        };

        #endregion

        #region Private-Members

        private static string UnsupportedUnit => "ERR unsupported unit provided. please use M, KM, FT, MI";

        private static string NeedNumericRadius => "ERR need numeric radius";

        private static string RadiusNegative => "ERR radius cannot be negative";

        private static string NeedNumericWidth => "ERR need numeric width";

        private static string NeedNumericHeight => "ERR need numeric height";

        private static string BoxNegative => "ERR height or width cannot be negative";

        private static string CountNotPositive => "ERR COUNT must be > 0";

        private static string AnyNeedsCount => "ERR the ANY argument requires COUNT argument";

        #endregion

        #region Private-Methods

        private static string InvalidPair(double longitude, double latitude)
        {
            return "ERR invalid longitude,latitude pair " + FormatFixed6(longitude) + "," + FormatFixed6(latitude);
        }

        /// <summary>
        /// C <c>%f</c>: six decimals, <c>inf</c> and <c>-inf</c> for infinities.
        /// </summary>
        private static string FormatFixed6(double value)
        {
            if (Double.IsPositiveInfinity(value)) return "inf";
            if (Double.IsNegativeInfinity(value)) return "-inf";
            return value.ToString("F6", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Redis <c>extractLongLatOrReply</c>: both numbers, then the range check.
        /// </summary>
        private static void ParseLongLat(CommandArguments args, int index, out double longitude, out double latitude)
        {
            longitude = args.Double(index);
            latitude = args.Double(index + 1);
            if (!GeoHash.IsValid(longitude, latitude)) throw new CommandException(InvalidPair(longitude, latitude));
        }

        private static GeoUnitEnum ParseUnit(CommandArguments args, int index)
        {
            if (args.Is(index, "M")) return GeoUnitEnum.Meters;
            if (args.Is(index, "KM")) return GeoUnitEnum.Kilometers;
            if (args.Is(index, "FT")) return GeoUnitEnum.Feet;
            if (args.Is(index, "MI")) return GeoUnitEnum.Miles;
            throw new CommandException(UnsupportedUnit);
        }

        /// <summary>
        /// Redis <c>extractDistanceOrReply</c>: radius, sign, unit.
        /// </summary>
        private static void ParseRadius(CommandArguments args, int index, GeoSearchQuery query)
        {
            double radius = args.Double(index, NeedNumericRadius);
            if (radius < 0) throw new CommandException(RadiusNegative);
            query.Unit = ParseUnit(args, index + 1);
            query.Shape = GeoShapeEnum.Radius;
            query.Radius = radius;
        }

        /// <summary>
        /// Redis <c>extractBoxOrReply</c>: width, height, signs, unit.
        /// </summary>
        private static void ParseBox(CommandArguments args, int index, GeoSearchQuery query)
        {
            double width = args.Double(index, NeedNumericWidth);
            double height = args.Double(index + 1, NeedNumericHeight);
            if (height < 0 || width < 0) throw new CommandException(BoxNegative);
            query.Unit = ParseUnit(args, index + 2);
            query.Shape = GeoShapeEnum.Box;
            query.Width = width;
            query.Height = height;
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            GeoAddRequest request = new GeoAddRequest { Key = args.Key(1) };
            int index = 2;
            while (index < args.Count)
            {
                if (args.Is(index, "NX")) request.OnlyIfNew = true;
                else if (args.Is(index, "XX")) request.OnlyIfExists = true;
                else if (args.Is(index, "CH")) request.ReturnChanged = true;
                else break;
                index++;
            }
            int remaining = args.Count - index;
            if (remaining % 3 != 0 || (request.OnlyIfNew && request.OnlyIfExists)) throw new CommandException(RedisErrors.Syntax);
            for (int i = index; i < args.Count; i += 3)
            {
                double longitude;
                double latitude;
                ParseLongLat(args, i, out longitude, out latitude);
                request.Points.Add(new GeoPoint { Member = args.Bytes(i + 2), Longitude = longitude, Latitude = latitude });
            }
            if (request.Points.Count == 0) throw new CommandException(RedisErrors.Syntax);
            return new DataTypeCommand<GeoAddRequest, CountResult>(spec, request,
                (e, c, r, t) => e.GeoAddAsync(c, r, t), GeoReplies.Add);
        }

        private static DataTypeCommand ParsePosition(CommandArguments args, DataTypeCommandSpec spec)
        {
            GeoMembersRequest request = new GeoMembersRequest
            {
                Key = args.Key(1),
                Members = args.BytesList(2, args.Count - 2)
            };
            return new DataTypeCommand<GeoMembersRequest, GeoPositionResult>(spec, request,
                (e, c, r, t) => e.GeoPositionAsync(c, r, t), GeoReplies.Position);
        }

        private static DataTypeCommand ParseHash(CommandArguments args, DataTypeCommandSpec spec)
        {
            GeoMembersRequest request = new GeoMembersRequest
            {
                Key = args.Key(1),
                Members = args.BytesList(2, args.Count - 2)
            };
            return new DataTypeCommand<GeoMembersRequest, GeoHashResult>(spec, request,
                (e, c, r, t) => e.GeoHashAsync(c, r, t), GeoReplies.Hash);
        }

        private static DataTypeCommand ParseDistance(CommandArguments args, DataTypeCommandSpec spec)
        {
            GeoDistanceRequest request = new GeoDistanceRequest
            {
                Key = args.Key(1),
                FirstMember = args.Bytes(2),
                SecondMember = args.Bytes(3)
            };
            if (args.Count == 5) request.Unit = ParseUnit(args, 4);
            else if (args.Count > 5) throw new CommandException(RedisErrors.Syntax);
            return new DataTypeCommand<GeoDistanceRequest, GeoDistanceResult>(spec, request,
                (e, c, r, t) => e.GeoDistanceAsync(c, r, t), GeoReplies.Distance);
        }

        /// <summary>
        /// Redis <c>georadiusGeneric</c> for all six search commands.
        /// </summary>
        private static DataTypeCommand ParseSearch(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool isSearch = spec.Name == "GEOSEARCH" || spec.Name == "GEOSEARCHSTORE";
            bool isSearchStore = spec.Name == "GEOSEARCHSTORE";
            bool byCoordinates = spec.Name == "GEORADIUS" || spec.Name == "GEORADIUS_RO";
            bool byMember = spec.Name == "GEORADIUSBYMEMBER" || spec.Name == "GEORADIUSBYMEMBER_RO";
            bool noStore = spec.Name.EndsWith("_RO", StringComparison.Ordinal);

            GeoSearchQuery query = new GeoSearchQuery();
            string source;
            string? storeKey = null;
            bool storeDistance = false;
            int baseArgs;
            if (byCoordinates)
            {
                source = args.Key(1);
                baseArgs = 6;
                double longitude;
                double latitude;
                ParseLongLat(args, 2, out longitude, out latitude);
                query.FromLongitude = longitude;
                query.FromLatitude = latitude;
                ParseRadius(args, 4, query);
            }
            else if (byMember)
            {
                source = args.Key(1);
                baseArgs = 5;
                query.FromMember = args.Bytes(2);
                ParseRadius(args, 3, query);
            }
            else if (isSearchStore)
            {
                storeKey = args.Key(1);
                source = args.Key(2);
                baseArgs = 3;
            }
            else
            {
                source = args.Key(1);
                baseArgs = 2;
            }

            bool withDistance = false;
            bool withHash = false;
            bool withCoordinates = false;
            bool fromMember = false;
            bool fromLocation = false;
            bool byRadius = false;
            bool byBox = false;
            int remaining = args.Count - baseArgs;
            for (int i = 0; i < remaining; i++)
            {
                int at = baseArgs + i;
                if (args.Is(at, "WITHDIST"))
                {
                    withDistance = true;
                }
                else if (args.Is(at, "WITHHASH"))
                {
                    withHash = true;
                }
                else if (args.Is(at, "WITHCOORD"))
                {
                    withCoordinates = true;
                }
                else if (args.Is(at, "ANY"))
                {
                    query.Any = true;
                }
                else if (args.Is(at, "ASC"))
                {
                    query.Order = SortOrderEnum.Ascending;
                }
                else if (args.Is(at, "DESC"))
                {
                    query.Order = SortOrderEnum.Descending;
                }
                else if (args.Is(at, "COUNT") && i + 1 < remaining)
                {
                    long count = args.Long(at + 1);
                    if (count <= 0) throw new CommandException(CountNotPositive);
                    query.Count = count;
                    i++;
                }
                else if (args.Is(at, "STORE") && i + 1 < remaining && !noStore && !isSearch)
                {
                    storeKey = args.Key(at + 1);
                    storeDistance = false;
                    i++;
                }
                else if (args.Is(at, "STOREDIST") && i + 1 < remaining && !noStore && !isSearch)
                {
                    storeKey = args.Key(at + 1);
                    storeDistance = true;
                    i++;
                }
                else if (args.Is(at, "STOREDIST") && isSearchStore)
                {
                    storeDistance = true;
                }
                else if (args.Is(at, "FROMMEMBER") && i + 1 < remaining && isSearch && !fromLocation)
                {
                    query.FromMember = args.Bytes(at + 1);
                    fromMember = true;
                    i++;
                }
                else if (args.Is(at, "FROMLONLAT") && i + 2 < remaining && isSearch && !fromMember)
                {
                    double longitude;
                    double latitude;
                    ParseLongLat(args, at + 1, out longitude, out latitude);
                    query.FromLongitude = longitude;
                    query.FromLatitude = latitude;
                    fromLocation = true;
                    i += 2;
                }
                else if (args.Is(at, "BYRADIUS") && i + 2 < remaining && isSearch && !byBox)
                {
                    ParseRadius(args, at + 1, query);
                    byRadius = true;
                    i += 2;
                }
                else if (args.Is(at, "BYBOX") && i + 3 < remaining && isSearch && !byRadius)
                {
                    ParseBox(args, at + 1, query);
                    byBox = true;
                    i += 3;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }

            if (storeKey != null && (withDistance || withHash || withCoordinates))
            {
                throw new CommandException("ERR " + (isSearchStore ? "GEOSEARCHSTORE" : "STORE option in GEORADIUS") + " is not compatible with WITHDIST, WITHHASH and WITHCOORD options");
            }
            if (isSearch && !(fromMember || fromLocation))
            {
                throw new CommandException("ERR exactly one of FROMMEMBER or FROMLONLAT can be specified for " + args.Text(0));
            }
            if (isSearch && !(byRadius || byBox))
            {
                throw new CommandException("ERR exactly one of BYRADIUS and BYBOX can be specified for " + args.Text(0));
            }
            if (query.Any && query.Count == 0) throw new CommandException(AnyNeedsCount);
            if (query.Count != 0 && query.Order == SortOrderEnum.None && !query.Any) query.Order = SortOrderEnum.Ascending;

            if (storeKey != null)
            {
                GeoSearchStoreRequest store = new GeoSearchStoreRequest
                {
                    Destination = storeKey,
                    Source = source,
                    Query = query,
                    StoreDistance = storeDistance
                };
                return new DataTypeCommand<GeoSearchStoreRequest, CountResult>(spec, store,
                    (e, c, r, t) => e.GeoSearchStoreAsync(c, r, t), GeoReplies.SearchStore);
            }
            GeoSearchRequest request = new GeoSearchRequest
            {
                Key = source,
                Query = query,
                WithCoordinates = withCoordinates,
                WithDistance = withDistance,
                WithHash = withHash
            };
            return new DataTypeCommand<GeoSearchRequest, GeoSearchResult>(spec, request,
                (e, c, r, t) => e.GeoSearchAsync(c, r, t), GeoReplies.Search);
        }

        #endregion
    }
}
