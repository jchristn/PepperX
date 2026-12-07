namespace Test.Shared.Suites.Parsing
{
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-GEO: <c>GEOADD</c>, <c>GEOPOS</c>, <c>GEODIST</c>, <c>GEOHASH</c>, <c>GEOSEARCH</c>,
    /// <c>GEOSEARCHSTORE</c>, <c>GEORADIUS</c>, <c>GEORADIUSBYMEMBER</c>, and the <c>_RO</c> forms.
    /// </summary>
    internal static class GeoParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-GEO-01", "GEOADD, GEOPOS, GEODIST, and GEOHASH build their requests", () =>
            {
                GeoAddRequest add = ParserKit.Request<GeoAddRequest>("geoadd", "k", "xx", "CH", "13.361389", "38.115556", "Palermo", "-180", "85.05112878", "edge");
                Check.True(add.OnlyIfExists && add.ReturnChanged && !add.OnlyIfNew, "XX CH");
                Check.Equal(2, add.Points.Count, "points");
                Check.Equal(13.361389, add.Points[0].Longitude, "longitude");
                Check.Equal(38.115556, add.Points[0].Latitude, "latitude");
                Check.Equal("Palermo", Encoding.UTF8.GetString(add.Points[0].Member), "member");
                Check.Equal(-180.0, add.Points[1].Longitude, "edge longitude");
                Check.Equal(2, ParserKit.Request<GeoMembersRequest>("GEOPOS", "k", "a", "b").Members.Count, "GEOPOS members");
                Check.Equal(0, ParserKit.Request<GeoMembersRequest>("GEOHASH", "k").Members.Count, "GEOHASH no members");
                GeoDistanceRequest dist = ParserKit.Request<GeoDistanceRequest>("GEODIST", "k", "a", "b", "Mi");
                Check.Equal(GeoUnitEnum.Miles, dist.Unit, "unit");
                Check.Equal(GeoUnitEnum.Meters, ParserKit.Request<GeoDistanceRequest>("GEODIST", "k", "a", "b").Unit, "default unit");
                Check.Equal(GeoUnitEnum.Feet, ParserKit.Request<GeoDistanceRequest>("GEODIST", "k", "a", "b", "FT").Unit, "feet");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-GEO-02", "Searches build search or store requests", () =>
            {
                GeoSearchRequest search = ParserKit.Request<GeoSearchRequest>("GEOSEARCH", "k", "FROMLONLAT", "15", "37", "BYBOX", "400", "300", "km", "DESC", "COUNT", "3", "ANY", "WITHCOORD", "WITHHASH");
                Check.Equal("k", search.Key, "key");
                Check.True(search.Query.FromMember == null && search.Query.FromLongitude == 15 && search.Query.FromLatitude == 37, "centre");
                Check.True(search.Query.Shape == GeoShapeEnum.Box && search.Query.Width == 400 && search.Query.Height == 300, "box");
                Check.Equal(GeoUnitEnum.Kilometers, search.Query.Unit, "unit");
                Check.True(search.Query.Order == SortOrderEnum.Descending && search.Query.Count == 3 && search.Query.Any, "order, count, any");
                Check.True(search.WithCoordinates && search.WithHash && !search.WithDistance, "with options");
                GeoSearchRequest counted = ParserKit.Request<GeoSearchRequest>("GEOSEARCH", "k", "FROMMEMBER", "m", "BYRADIUS", "1", "m", "COUNT", "2");
                Check.Equal(SortOrderEnum.Ascending, counted.Query.Order, "COUNT without ANY sorts ascending");
                Check.Equal("m", Encoding.UTF8.GetString(counted.Query.FromMember!), "from member");
                Check.Equal(SortOrderEnum.None, ParserKit.Request<GeoSearchRequest>("GEOSEARCH", "k", "FROMMEMBER", "m", "BYRADIUS", "1", "m", "COUNT", "2", "ANY").Query.Order, "ANY keeps no order");
                GeoSearchStoreRequest store = ParserKit.Request<GeoSearchStoreRequest>("GEOSEARCHSTORE", "d", "s", "FROMLONLAT", "1", "2", "BYRADIUS", "5", "mi", "STOREDIST");
                Check.True(store.Destination == "d" && store.Source == "s" && store.StoreDistance, "GEOSEARCHSTORE STOREDIST");
                Check.Equal(2, store.GetKeys().Count, "store keys");
                GeoSearchRequest radius = ParserKit.Request<GeoSearchRequest>("GEORADIUS", "k", "15", "37", "200", "km", "WITHDIST");
                Check.True(radius.Query.Shape == GeoShapeEnum.Radius && radius.Query.Radius == 200 && radius.WithDistance, "GEORADIUS search");
                GeoSearchStoreRequest radiusStore = ParserKit.Request<GeoSearchStoreRequest>("GEORADIUS", "k", "15", "37", "200", "km", "STOREDIST", "d1", "STORE", "d2");
                Check.True(radiusStore.Destination == "d2" && !radiusStore.StoreDistance && radiusStore.Source == "k", "last STORE wins");
                GeoSearchStoreRequest memberStore = ParserKit.Request<GeoSearchStoreRequest>("GEORADIUSBYMEMBER", "k", "m", "1", "ft", "STOREDIST", "d");
                Check.True(memberStore.StoreDistance && memberStore.Query.Unit == GeoUnitEnum.Feet && Encoding.UTF8.GetString(memberStore.Query.FromMember!) == "m", "GEORADIUSBYMEMBER STOREDIST");
                GeoSearchRequest ro = ParserKit.Request<GeoSearchRequest>("GEORADIUSBYMEMBER_RO", "k", "m", "1", "km", "ASC");
                Check.Equal(SortOrderEnum.Ascending, ro.Query.Order, "_RO order");
            }));

            cases.Add(ParserKit.Diff("T-PRS-GEO-03", "GEOADD, GEODIST, and search argument errors match Redis", async r =>
            {
                string g = r.Key("g");
                string d = r.Key("d");
                await r.Run("GEOADD", g, "13.361389", "38.115556", "Palermo");
                await SameErrors(r, new string[][]
                {
                    new[] { "GEOADD", g, "NX", "XX", "1", "2", "a" },
                    new[] { "GEOADD", g, "1", "2", "a", "3" },
                    new[] { "GEOADD", g, "x", "2", "a" },
                    new[] { "GEOADD", g, "1", "x", "a" },
                    new[] { "GEOADD", g, "nan", "2", "a" },
                    new[] { "GEOADD", g, "181", "2", "a" },
                    new[] { "GEOADD", g, "1", "86", "a" },
                    new[] { "GEOADD", g, "-180.5", "-85.1", "a" },
                    new[] { "GEOADD", g, "inf", "0", "a" },
                    new[] { "GEOADD", g, "1", "86", "a", "x", "y", "z" },
                    new[] { "GEOADD", g, "1", "2", "a", "x", "2", "b" },
                    new[] { "GEOADD", g, "CH", "1", "2" },
                    new[] { "GEOADD", g, "GT", "1", "2", "a" },
                    new[] { "GEOADD", g, "NX", "CH", "CH" },
                    new[] { "GEODIST", g, "a", "b", "x" },
                    new[] { "GEODIST", g, "a", "b", "km", "x" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "x", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "-1", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "xx" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYBOX", "x", "1", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYBOX", "1", "x", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYBOX", "-1", "1", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYBOX", "1", "-1", "zz" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "200", "37", "BYBOX", "1", "1", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "x", "37", "BYBOX", "1", "1", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "COUNT", "0" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "COUNT", "x" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "COUNT" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "ANY" },
                    new[] { "geosearch", g, "FROMLONLAT", "15", "37", "WITHDIST", "WITHHASH" },
                    new[] { "geoSearch", g, "BYRADIUS", "1", "km", "WITHDIST", "WITHHASH" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "FROMMEMBER", "Palermo", "BYRADIUS", "1", "km" },
                    new[] { "GEOSEARCH", g, "FROMMEMBER", "Palermo", "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "BYBOX", "1", "1", "km" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "STOREDIST" },
                    new[] { "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "STORE", d },
                    new[] { "GEOSEARCHSTORE", d, g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "WITHDIST" },
                    new[] { "GEOSEARCHSTORE", d, g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "STORE", d },
                    new[] { "GEOSEARCHSTORE", d, g, "BYRADIUS", "1", "km", "FROMLONLAT", "15" },
                    new[] { "GEORADIUS", g, "15", "37", "1", "km", "STORE", d, "WITHDIST" },
                    new[] { "GEORADIUS", g, "15", "37", "1", "km", "WITHHASH", "STOREDIST", d },
                    new[] { "GEORADIUS_RO", g, "15", "37", "1", "km", "STORE", d },
                    new[] { "GEORADIUS", g, "15", "37", "1", "km", "FROMLONLAT", "1", "2" },
                    new[] { "GEORADIUS", g, "15", "37", "1", "km", "STORE" },
                    new[] { "GEORADIUS", g, "200", "37", "1", "km" },
                    new[] { "GEORADIUS", g, "15", "37", "x", "km" },
                    new[] { "GEORADIUS", g, "15", "37", "1", "parsecs" },
                    new[] { "GEORADIUS", g, "15", "37", "1", "km", "COUNT", "-3" },
                    new[] { "GEORADIUS", g, "15", "37", "1", "km", "ANY" },
                    new[] { "GEORADIUSBYMEMBER", g, "Palermo", "x", "km" },
                    new[] { "GEORADIUSBYMEMBER", g, "Palermo", "1", "km", "STORE", d, "WITHCOORD" },
                    new[] { "GEORADIUSBYMEMBER_RO", g, "Palermo", "1", "km", "STOREDIST", d },
                    new[] { "GEORADIUSBYMEMBER", g, "Palermo", "1", "km", "BYBOX", "1", "1", "km" }
                });
                await r.SameAccept("GEORADIUS", g, "15", "37", "1", "km", "COUNT", "1", "ANY", "ASC", "DESC", "WITHCOORD");
                await r.SameAccept("GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "FROMLONLAT", "15", "37");
                await r.SameAccept("GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "1", "km", "BYRADIUS", "2", "KM");
                await r.SameAccept("GEOSEARCHSTORE", d, g, "FROMMEMBER", "Palermo", "BYBOX", "1", "1", "m", "STOREDIST", "STOREDIST");
                await r.SameAccept("GEOADD", g, "CH", "NX", "1", "2", "b");
                await r.SameAccept("GEODIST", g, "a", "b", "KM");
            }));

            cases.Add(ParserKit.Diff("T-PRS-GEO-04", "Geo replies match Redis in RESP2 and RESP3", async r =>
            {
                string g = r.Key("g");
                string d = r.Key("d");
                string none = r.Key("none");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", g, d);
                    await Same<GeoAddRequest, CountResult>(r, p, new CountResult { Count = 2 }, "GEOADD", g, "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania");
                    GeoPositionResult pos = new GeoPositionResult();
                    pos.Positions.Add(new GeoCoordinate { Longitude = 13.361389338970184, Latitude = 38.1155563954963 });
                    pos.Positions.Add(null);
                    await Same<GeoMembersRequest, GeoPositionResult>(r, p, pos, "GEOPOS", g, "Palermo", "nope");
                    await Same<GeoMembersRequest, GeoPositionResult>(r, p, new GeoPositionResult(), "GEOPOS", g);
                    await Same<GeoDistanceRequest, GeoDistanceResult>(r, p, new GeoDistanceResult { Distance = 166.27415156960038 }, "GEODIST", g, "Palermo", "Catania", "km");
                    await Same<GeoDistanceRequest, GeoDistanceResult>(r, p, new GeoDistanceResult(), "GEODIST", g, "Palermo", "nope");
                    GeoHashResult hash = new GeoHashResult();
                    hash.Hashes.Add("sqc8b49rny0");
                    hash.Hashes.Add(null);
                    await Same<GeoMembersRequest, GeoHashResult>(r, p, hash, "GEOHASH", g, "Palermo", "nope");
                    GeoSearchResult found = new GeoSearchResult();
                    found.Items.Add(new GeoSearchItem { Member = Encoding.UTF8.GetBytes("Catania"), Distance = 56.4413, Hash = 3479447370796909, Longitude = 15.087267458438873, Latitude = 37.50266842333162 });
                    found.Items.Add(new GeoSearchItem { Member = Encoding.UTF8.GetBytes("Palermo"), Distance = 190.4424, Hash = 3479099956230698, Longitude = 13.361389338970184, Latitude = 38.1155563954963 });
                    await Same<GeoSearchRequest, GeoSearchResult>(r, p, found, "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "ASC", "WITHCOORD", "WITHDIST", "WITHHASH");
                    await Same<GeoSearchRequest, GeoSearchResult>(r, p, found, "GEOSEARCH", g, "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "ASC");
                    await Same<GeoSearchRequest, GeoSearchResult>(r, p, found, "GEORADIUS", g, "15", "37", "200", "km", "ASC", "WITHDIST");
                    await Same<GeoSearchRequest, GeoSearchResult>(r, p, found, "GEORADIUS_RO", g, "15", "37", "200", "km", "ASC", "WITHCOORD");
                    await Same<GeoSearchRequest, GeoSearchResult>(r, p, new GeoSearchResult(), "GEORADIUSBYMEMBER", none, "x", "1", "km");
                    await Same<GeoSearchStoreRequest, CountResult>(r, p, new CountResult { Count = 2 }, "GEOSEARCHSTORE", d, g, "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "STOREDIST");
                    await Same<GeoSearchStoreRequest, CountResult>(r, p, new CountResult { Count = 1 }, "GEORADIUSBYMEMBER", g, "Palermo", "1", "km", "STORE", d);
                }
            }));
        }

        private static async Task SameErrors(RedisPair r, string[][] commands)
        {
            foreach (string[] c in commands) await r.SameError(c);
        }

        private static async Task Same<TRequest, TResult>(RedisPair r, ReplyProtocolEnum p, TResult result, params string[] args) where TRequest : DataTypeRequest
        {
            await r.SameReply(p, ParserKit.Map<TRequest, TResult>(ParserKit.Parse(args), result, p), args);
        }
    }
}
