namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-GEO: the geospatial family over RESP (per target). Every deterministic reply is a parity script against the
    /// pinned Redis in RESP2 and RESP3, so coordinates, distances, hashes, and search order match to the digit;
    /// the encoding hint is checked at engine level.
    /// </summary>
    public static class RespGeoSuite
    {
        #region Private-Members

        private const string SuiteId = "RespGeo";

        /// <summary>
        /// Sicily plus a few more cities, shared by most scripts.
        /// </summary>
        private const string Cities = @"
GEOADD {p}g 13.361389 38.115556 Palermo 15.087269 37.502669 Catania 13.583333 37.316667 Agrigento
GEOADD {p}g 12.496366 41.902782 Rome 14.268124 40.851775 Naples 9.189982 45.464204 Milan 15.554 38.193 Messina
";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // GEOADD (5).
            cases.Add(Parity("T-GEO-01", "GEOADD NX adds only new members", @"
GEOADD {p}g 13.361389 38.115556 Palermo
GEOADD {p}g NX 13.0 38.0 Palermo 15.087269 37.502669 Catania
GEOPOS {p}g Palermo Catania
GEOADD {p}g NX CH 13.0 38.0 Palermo
GEOADD {p}g NX XX 13.0 38.0 Palermo
ZCARD {p}g
"));
            cases.Add(Parity("T-GEO-02", "GEOADD XX updates only existing members", @"
GEOADD {p}g 13.361389 38.115556 Palermo
GEOADD {p}g XX 13.5 38.5 Palermo 15.087269 37.502669 Catania
GEOPOS {p}g Palermo Catania
GEOADD {p}g XX 13.5 38.5 Missing
EXISTS {p}none
GEOADD {p}none XX 1 1 a
EXISTS {p}none
"));
            cases.Add(Parity("T-GEO-03", "GEOADD CH counts changed and added members", @"
GEOADD {p}g 13.361389 38.115556 Palermo 15.087269 37.502669 Catania
GEOADD {p}g CH 13.361389 38.115556 Palermo 15.1 37.6 Catania 14 39 New
GEOADD {p}g 13.4 38.2 Palermo
GEOADD {p}g CH 13.4 38.2 Palermo
GEOADD {p}g XX CH 1 2 Palermo
GEOADD {p}g CH XX NX 1 2 Palermo
GEOADD {p}g CH CH 1 2 Palermo
"));
            cases.Add(Parity("T-GEO-04", "GEOADD refuses an invalid longitude", @"
GEOADD {p}g 180.1 10 a
GEOADD {p}g -180.0000001 10 a
GEOADD {p}g 180 10 edge -180 -10 edge2
GEOADD {p}g abc 10 a
GEOADD {p}g inf 10 a
GEOADD {p}g 10 20 ok 181 10 bad
EXISTS {p}g
GEOPOS {p}g edge edge2 ok
"));
            cases.Add(Parity("T-GEO-05", "GEOADD refuses an invalid latitude and bad arity", @"
GEOADD {p}g 10 85.06 a
GEOADD {p}g 10 85.05112878 a
GEOADD {p}g 10 -85.05112878 b
GEOADD {p}g 10 -86 a
GEOADD {p}g 10 nan a
GEOADD {p}g 10 20
GEOADD {p}g 10 20 a 30
GEOADD {p}g NX 10 20
GEOADD {p}g FOO 10 20 a
GEOPOS {p}g a b
"));

            // GEOPOS (2).
            cases.Add(Parity("T-GEO-06", "GEOPOS for present members", Cities + @"
GEOPOS {p}g Palermo Catania Agrigento Rome Naples Milan Messina
GEOADD {p}e 0 0 zero 180 85.05112878 corner -180 -85.05112878 other 0.000001 -0.000001 tiny
GEOPOS {p}e zero corner other tiny
"));
            cases.Add(Parity("T-GEO-07", "GEOPOS for missing members and keys", Cities + @"
GEOPOS {p}g nobody
GEOPOS {p}g Palermo nobody Catania
GEOPOS {p}missing a b
GEOPOS {p}g
"));

            // GEODIST (4).
            cases.Add(Parity("T-GEO-08", "GEODIST in meters", Cities + @"
GEODIST {p}g Palermo Catania
GEODIST {p}g Palermo Catania m
GEODIST {p}g Palermo Palermo
GEODIST {p}g Palermo nobody
GEODIST {p}missing a b
GEODIST {p}g Milan Messina M
"));
            cases.Add(Parity("T-GEO-09", "GEODIST in kilometers", Cities + @"
GEODIST {p}g Palermo Catania km
GEODIST {p}g Rome Milan KM
GEODIST {p}g Naples Agrigento km
GEODIST {p}g Palermo Catania parsecs
GEODIST {p}g Palermo Catania km extra
"));
            cases.Add(Parity("T-GEO-10", "GEODIST in miles", Cities + @"
GEODIST {p}g Palermo Catania mi
GEODIST {p}g Rome Milan MI
GEODIST {p}g Messina Milan mi
"));
            cases.Add(Parity("T-GEO-11", "GEODIST in feet", Cities + @"
GEODIST {p}g Palermo Catania ft
GEODIST {p}g Rome Naples FT
GEODIST {p}g Messina Catania ft
"));

            // GEOHASH (1).
            cases.Add(Parity("T-GEO-12", "GEOHASH strings equal Redis", Cities + @"
GEOHASH {p}g Palermo Catania Agrigento Rome Naples Milan Messina nobody
GEOHASH {p}missing a
GEOHASH {p}g
GEOADD {p}e 180 85.05112878 corner -180 -85.05112878 other 0 0 zero
GEOHASH {p}e corner other zero
"));

            // GEOSEARCH (14).
            cases.Add(Parity("T-GEO-13", "GEOSEARCH FROMMEMBER BYRADIUS", Cities + @"
GEOSEARCH {p}g FROMMEMBER Palermo BYRADIUS 200 km ASC
GEOSEARCH {p}g FROMMEMBER Catania BYRADIUS 100000 m ASC
GEOSEARCH {p}g FROMMEMBER Rome BYRADIUS 0 km
GEOSEARCH {p}g FROMMEMBER nobody BYRADIUS 10 km
GEOSEARCH {p}missing FROMMEMBER a BYRADIUS 10 km
"));
            cases.Add(Parity("T-GEO-14", "GEOSEARCH FROMLONLAT BYRADIUS", Cities + @"
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 200 km ASC
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 124.3 mi ASC
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 1 ft
GEOSEARCH {p}g FROMLONLAT 200 37 BYRADIUS 10 km
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS -1 km
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS abc km
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 10 yards
"));
            cases.Add(Parity("T-GEO-15", "GEOSEARCH FROMLONLAT BYBOX", Cities + @"
GEOSEARCH {p}g FROMLONLAT 14 38 BYBOX 400 400 km ASC
GEOSEARCH {p}g FROMLONLAT 14 38 BYBOX 300 100 km ASC WITHDIST
GEOSEARCH {p}g FROMLONLAT 14 38 BYBOX 100 300 km ASC WITHDIST
GEOSEARCH {p}g FROMLONLAT 12 42 BYBOX 1 1 m
GEOSEARCH {p}g FROMLONLAT 14 38 BYBOX -1 10 km
GEOSEARCH {p}g FROMLONLAT 14 38 BYBOX x 10 km
GEOSEARCH {p}g FROMLONLAT 14 38 BYBOX 10 y km
"));
            cases.Add(Parity("T-GEO-16", "GEOSEARCH FROMMEMBER BYBOX", Cities + @"
GEOSEARCH {p}g FROMMEMBER Palermo BYBOX 500 500 km ASC
GEOSEARCH {p}g FROMMEMBER Naples BYBOX 1500 600 mi DESC WITHDIST
GEOSEARCH {p}g FROMMEMBER Milan BYBOX 10 10 km
"));
            cases.Add(Parity("T-GEO-17", "GEOSEARCH ASC orders by distance", Cities + @"
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km ASC
GEOSEARCH {p}g FROMMEMBER Milan BYRADIUS 2000 km ASC WITHDIST
GEOSEARCH {p}g FROMLONLAT 14 39 BYBOX 3000 3000 km ASC
"));
            cases.Add(Parity("T-GEO-18", "GEOSEARCH DESC orders by distance", Cities + @"
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km DESC
GEOSEARCH {p}g FROMMEMBER Milan BYRADIUS 2000 km DESC WITHDIST
GEOSEARCH {p}g FROMLONLAT 14 39 BYBOX 3000 3000 km ASC DESC
"));
            cases.Add(Parity("T-GEO-19", "GEOSEARCH COUNT without ANY returns the nearest", Cities + @"
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 3
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 3 DESC
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 100 ASC
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 0
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT -1
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT x
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT
"));
            cases.Add(Parity("T-GEO-20", "GEOSEARCH COUNT with ANY", Cities + @"
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 7 ANY
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 7 ANY ASC
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 2 ANY ASC
@len GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km COUNT 2 ANY
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km ANY
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km ANY COUNT 2 ASC
"));
            cases.Add(Parity("T-GEO-21", "GEOSEARCH WITHCOORD", Cities + @"
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 300 km ASC WITHCOORD
GEOSEARCH {p}g FROMMEMBER Rome BYBOX 600 600 km DESC WITHCOORD
"));
            cases.Add(Parity("T-GEO-22", "GEOSEARCH WITHDIST in each unit", Cities + @"
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 300 km ASC WITHDIST
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 300000 m ASC WITHDIST
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 200 mi ASC WITHDIST
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 1000000 ft ASC WITHDIST
"));
            cases.Add(Parity("T-GEO-23", "GEOSEARCH WITHHASH", Cities + @"
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 300 km ASC WITHHASH
GEOSEARCH {p}g FROMMEMBER Milan BYRADIUS 10 km WITHHASH
"));
            cases.Add(Parity("T-GEO-24", "GEOSEARCH with every WITH option", Cities + @"
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 300 km ASC WITHHASH WITHDIST WITHCOORD
GEOSEARCH {p}g FROMMEMBER Naples BYBOX 2000 2000 km DESC COUNT 4 WITHCOORD WITHDIST WITHHASH
GEOSEARCH {p}g FROMMEMBER Naples BYBOX 2000 2000 km COUNT 4 ANY WITHDIST
"));
            cases.Add(Parity("T-GEO-25", "GEOSEARCH without an order returns Redis's box order", Cities + @"
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km
GEOSEARCH {p}g FROMLONLAT 14 39 BYRADIUS 2000 km WITHDIST
GEOSEARCH {p}g FROMLONLAT 14 39 BYBOX 3000 3000 km WITHHASH
GEOSEARCH {p}g FROMMEMBER Messina BYRADIUS 400 km
"));
            cases.Add(Parity("T-GEO-26", "GEOSEARCH argument errors", Cities + @"
GEOSEARCH {p}g BYRADIUS 10 km
GEOSEARCH {p}g FROMLONLAT 15 37
GEOSEARCH {p}g FROMLONLAT 15 37 FROMMEMBER Palermo BYRADIUS 10 km
GEOSEARCH {p}g FROMMEMBER Palermo FROMLONLAT 15 37 BYRADIUS 10 km
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 10 km BYBOX 1 1 km
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 10 km STOREDIST
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 10 km STORE {p}d
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 10 km FOO
GEOSEARCH {p}g FROMLONLAT x 37 BYRADIUS 10 km
GEOSEARCH {p}g FROMLONLAT 15
SET {p}s v
GEOSEARCH {p}s FROMLONLAT 15 37 BYRADIUS 10 km
GEOSEARCH {p}s FROMMEMBER a BYRADIUS 10 km
"));

            // GEOSEARCHSTORE (2).
            cases.Add(Parity("T-GEO-27", "GEOSEARCHSTORE without STOREDIST stores geohash scores", Cities + @"
GEOSEARCHSTORE {p}d {p}g FROMLONLAT 15 37 BYRADIUS 300 km ASC
ZRANGE {p}d 0 -1 WITHSCORES
GEOPOS {p}d Palermo
GEOSEARCHSTORE {p}d {p}g FROMLONLAT 15 37 BYRADIUS 300 km COUNT 2
ZRANGE {p}d 0 -1 WITHSCORES
GEOSEARCHSTORE {p}d {p}g FROMLONLAT 0 0 BYRADIUS 1 km
EXISTS {p}d
GEOSEARCHSTORE {p}d {p}missing FROMLONLAT 0 0 BYRADIUS 1 km
GEOSEARCHSTORE {p}d {p}g FROMLONLAT 15 37 BYRADIUS 300 km WITHDIST
GEOSEARCHSTORE {p}d {p}g FROMLONLAT 15 37 BYRADIUS 300 km WITHCOORD
SET {p}s v
GEOSEARCHSTORE {p}s {p}g FROMLONLAT 15 37 BYRADIUS 300 km
TYPE {p}s
"));
            cases.Add(Parity("T-GEO-28", "GEOSEARCHSTORE with STOREDIST stores distances", Cities + @"
GEOSEARCHSTORE {p}d {p}g FROMLONLAT 15 37 BYRADIUS 300 km ASC STOREDIST
ZRANGE {p}d 0 -1 WITHSCORES
GEOSEARCHSTORE {p}d {p}g FROMMEMBER Rome BYBOX 1000 1000 mi DESC COUNT 3 STOREDIST
ZRANGE {p}d 0 -1 WITHSCORES
GEOSEARCHSTORE {p}g {p}g FROMMEMBER Palermo BYRADIUS 100 km STOREDIST
ZRANGE {p}g 0 -1 WITHSCORES
"));

            // Legacy GEORADIUS forms (6).
            cases.Add(Parity("T-GEO-29", "GEORADIUS with options", Cities + @"
GEORADIUS {p}g 15 37 200 km
GEORADIUS {p}g 15 37 200 km WITHDIST ASC
GEORADIUS {p}g 15 37 200 km WITHCOORD WITHDIST WITHHASH DESC COUNT 2
GEORADIUS {p}g 15 37 2000 km COUNT 3 ANY
GEORADIUS {p}g 15 37 -1 km
GEORADIUS {p}g 15 37 200 parsecs
GEORADIUS {p}missing 15 37 200 km
"));
            cases.Add(Parity("T-GEO-30", "GEORADIUS STORE and STOREDIST", Cities + @"
GEORADIUS {p}g 15 37 200 km STORE {p}d
ZRANGE {p}d 0 -1 WITHSCORES
GEORADIUS {p}g 15 37 200 km STOREDIST {p}d ASC COUNT 2
ZRANGE {p}d 0 -1 WITHSCORES
GEORADIUS {p}g 15 37 200 km STORE {p}d WITHDIST
GEORADIUS {p}g 15 37 200 km STORE {p}d WITHCOORD
GEORADIUS {p}g 15 37 200 km STORE
GEORADIUS {p}g 0 0 1 km STORE {p}d
EXISTS {p}d
"));
            cases.Add(Parity("T-GEO-31", "GEORADIUSBYMEMBER with options", Cities + @"
GEORADIUSBYMEMBER {p}g Palermo 200 km
GEORADIUSBYMEMBER {p}g Palermo 200 km WITHDIST ASC
GEORADIUSBYMEMBER {p}g Rome 1000 km WITHCOORD WITHHASH DESC COUNT 3
GEORADIUSBYMEMBER {p}g nobody 200 km
GEORADIUSBYMEMBER {p}g Palermo 200 km STORE {p}d
ZRANGE {p}d 0 -1 WITHSCORES
GEORADIUSBYMEMBER {p}g Palermo 200 km STOREDIST {p}d
ZRANGE {p}d 0 -1 WITHSCORES
"));
            cases.Add(Parity("T-GEO-32", "GEORADIUS_RO reads and refuses STORE", Cities + @"
GEORADIUS_RO {p}g 15 37 200 km WITHDIST ASC
GEORADIUS_RO {p}g 15 37 2000 km COUNT 2 DESC WITHCOORD
GEORADIUS_RO {p}g 15 37 200 km STORE {p}d
GEORADIUS_RO {p}g 15 37 200 km STOREDIST {p}d
EXISTS {p}d
"));
            cases.Add(Parity("T-GEO-33", "GEORADIUSBYMEMBER_RO reads and refuses STORE", Cities + @"
GEORADIUSBYMEMBER_RO {p}g Palermo 200 km WITHDIST ASC
GEORADIUSBYMEMBER_RO {p}g Naples 2000 km COUNT 2 DESC WITHHASH
GEORADIUSBYMEMBER_RO {p}g Palermo 200 km STORE {p}d
GEORADIUSBYMEMBER_RO {p}g nobody 200 km
"));
            cases.Add(Parity("T-GEO-34", "Legacy forms refuse GEOSEARCH-only options", Cities + @"
GEORADIUS {p}g 15 37 200 km BYBOX 1 1 km
GEORADIUS {p}g 15 37 200 km FROMLONLAT 1 1
GEORADIUSBYMEMBER {p}g Palermo 200 km FROMMEMBER Rome
GEORADIUS {p}g 15 37 200 km COUNT 0
GEORADIUS {p}g 15 37 200 km ANY
GEORADIUS {p}g 15 37
GEORADIUSBYMEMBER {p}g Palermo 200
"));

            // Poles and antimeridian (2).
            cases.Add(Parity("T-GEO-35", "Searches near the poles equal Redis", @"
GEOADD {p}p 0 85 a 90 85 b 180 85 c -90 85 d 45 84.9 e 0 -85 s1 179.9 -85 s2 -179.9 -84.95 s3
GEOSEARCH {p}p FROMLONLAT 0 85.05 BYRADIUS 600 km ASC WITHDIST WITHCOORD
GEOSEARCH {p}p FROMLONLAT 100 85 BYRADIUS 1000 km ASC WITHDIST
GEOSEARCH {p}p FROMLONLAT 0 85 BYBOX 3000 500 km ASC WITHDIST
GEOSEARCH {p}p FROMLONLAT 180 -85 BYRADIUS 50 km ASC WITHDIST WITHHASH
GEODIST {p}p a c km
GEODIST {p}p s1 s2 km
GEOHASH {p}p a b c d e s1 s2 s3
GEOPOS {p}p a b c d e s1 s2 s3
"));
            cases.Add(Parity("T-GEO-36", "Searches across the antimeridian equal Redis", @"
GEOADD {p}a 179.5 0 east1 179.99 0.1 east2 -179.5 0 west1 -179.99 -0.1 west2 178 1 far 0 0 origin
GEOSEARCH {p}a FROMLONLAT 180 0 BYRADIUS 100 km ASC WITHDIST
GEOSEARCH {p}a FROMLONLAT -180 0 BYRADIUS 100 km DESC WITHDIST WITHCOORD
GEOSEARCH {p}a FROMMEMBER east1 BYBOX 200 50 km ASC WITHDIST
GEOSEARCH {p}a FROMMEMBER west2 BYRADIUS 300 km ASC
GEORADIUS {p}a 179.9 0 200 km ASC WITHDIST
GEODIST {p}a east2 west2 km
GEOHASH {p}a east1 east2 west1 west2 far origin
"));

            // Geo keys are sorted sets (3).
            cases.Add(EncodingHintCase());
            cases.Add(Parity("T-GEO-38", "ZRANGE and ZSCORE on a geo key", Cities + @"
TYPE {p}g
OBJECT ENCODING {p}g
ZRANGE {p}g 0 -1 WITHSCORES
ZRANGE {p}g 0 2
ZSCORE {p}g Palermo
ZRANK {p}g Milan
ZCARD {p}g
ZADD {p}g 3471579339700058 Plain
GEOPOS {p}g Plain
ZADD {p}g -5 Neg 9007199254740992 Huge
GEOPOS {p}g Neg Huge
GEOHASH {p}g Neg Huge
GEODIST {p}g Neg Palermo
"));
            cases.Add(Parity("T-GEO-39", "ZREM on a geo key", Cities + @"
ZREM {p}g Palermo Catania nobody
GEOPOS {p}g Palermo Catania Rome
GEOSEARCH {p}g FROMLONLAT 15 37 BYRADIUS 300 km ASC
ZREM {p}g Agrigento Rome Naples Milan Messina
EXISTS {p}g
GEOADD {p}g 1 1 a
ZREMRANGEBYRANK {p}g 0 -1
EXISTS {p}g
"));

            // Parity script and WRONGTYPE (1).
            cases.Add(Parity("T-GEO-40", "Geo parity script with WRONGTYPE for every command", Cities + @"
GEOADD {p}g CH 13.361389 38.115556 Palermo 2.352222 48.856613 Paris -0.127758 51.507351 London
GEODIST {p}g Paris London km
GEOSEARCH {p}g FROMMEMBER Paris BYRADIUS 2000 km ASC COUNT 4 WITHDIST WITHCOORD
GEOSEARCHSTORE {p}d {p}g FROMMEMBER London BYBOX 4000 4000 km DESC COUNT 5 STOREDIST
ZRANGE {p}d 0 -1 WITHSCORES
GEORADIUSBYMEMBER {p}g London 400 km WITHDIST
GEOHASH {p}g Paris London
ZINCRBY {p}g 1 Paris
GEOPOS {p}g Paris
GEOADD {p}g XX CH 2.352222 48.856613 Paris
GEOPOS {p}g Paris
SET {p}s v
GEOADD {p}s 1 1 a
GEOPOS {p}s a
GEODIST {p}s a b
GEOHASH {p}s a
GEOSEARCH {p}s FROMLONLAT 1 1 BYRADIUS 1 km
GEOSEARCHSTORE {p}d {p}s FROMLONLAT 1 1 BYRADIUS 1 km
GEOSEARCHSTORE {p}s {p}g FROMLONLAT 2 48 BYRADIUS 500 km
GEORADIUS {p}s 1 1 1 km
GEORADIUSBYMEMBER {p}s a 1 km
GEORADIUS_RO {p}s 1 1 1 km
GEORADIUSBYMEMBER_RO {p}s a 1 km
GET {p}s
RPUSH {p}l a
GEOADD {p}l 1 1 a
GEOSEARCH {p}l FROMMEMBER a BYRADIUS 1 km
"));

            cases.Add(Parity("T-GEO-41", "GEOSEARCH COUNT over thousands of dense points, with ties, matches Redis in every order", DenseSearchScript()));

            return new TestSuiteDescriptor(SuiteId, "RESP geospatial (T-GEO)", cases);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// 3,000 points in a 0.2-degree square, a tenth of them duplicated at the same coordinates (equal distances),
        /// then searches whose COUNT cut falls inside a crowd of near-equal distances. Off glibc PepperX ranks most
        /// points on a platform-math estimate and computes the exact distance only near the cut, so the reply,
        /// order, ties, and printed distances must still equal Redis.
        /// </summary>
        private static string DenseSearchScript()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            Random r = new Random(41);
            for (int batch = 0; batch < 30; batch++)
            {
                sb.Append("GEOADD {p}d");
                for (int i = 0; i < 100; i++)
                {
                    int n = batch * 100 + i;
                    double lon = 13.3 + r.NextDouble() * 0.2;
                    double lat = 38.0 + r.NextDouble() * 0.2;
                    sb.Append(System.FormattableString.Invariant($" {lon:F6} {lat:F6} m{n}"));
                    if (n % 10 == 0) sb.Append(System.FormattableString.Invariant($" {lon:F6} {lat:F6} twin{n}"));
                }
                sb.Append('\n');
            }
            string[] shapes = { "COUNT 1", "COUNT 5", "COUNT 10 ASC", "COUNT 10 DESC", "COUNT 25 ASC WITHDIST", "COUNT 25 DESC WITHDIST WITHCOORD", "COUNT 200 ASC WITHDIST", "ASC WITHDIST" };
            for (int q = 0; q < 24; q++)
            {
                double lon = 13.32 + r.NextDouble() * 0.16;
                double lat = 38.02 + r.NextDouble() * 0.16;
                double km = 1 + r.NextDouble() * 4;
                sb.Append(System.FormattableString.Invariant($"GEOSEARCH {{p}}d FROMLONLAT {lon:F6} {lat:F6} BYRADIUS {km:F3} km {shapes[q % shapes.Length]}\n"));
            }
            sb.Append("GEOSEARCH {p}d FROMMEMBER m7 BYRADIUS 3 km COUNT 10 ASC WITHDIST\n");
            sb.Append("GEOSEARCHSTORE {p}s {p}d FROMMEMBER m70 BYRADIUS 2 km COUNT 15 STOREDIST\n");
            sb.Append("ZRANGE {p}s 0 -1 WITHSCORES\n");
            return sb.ToString();
        }

        private static TestCaseDescriptor Parity(string id, string name, string script)
        {
            return RedisParityRunner.Case(SuiteId, id, id + ": " + name, script);
        }

        private static TestCaseDescriptor EncodingHintCase()
        {
            return DbTest.StackCase(SuiteId, "T-GEO-37", "T-GEO-37: Geo keys read as sorted sets with EncodingHint geo", async (stack, ct) =>
            {
                using (stack)
                {
                    ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                    IDataTypeEngine engine = stack.DataTypes ?? stack.CreateEngine();
                    try
                    {
                        Check.Equal(":2\r\n", await EngineScript.ExecuteAsync(engine, context, new[] { "GEOADD", "g", "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania" }, ct).ConfigureAwait(false), "GEOADD");
                        Check.Equal("+zset\r\n", await EngineScript.ExecuteAsync(engine, context, new[] { "TYPE", "g" }, ct).ConfigureAwait(false), "TYPE zset");
                        ValueReadResult read = await engine.ValueReadAsync(context, new ValueReadRequest { Key = "g" }, ct).ConfigureAwait(false);
                        Check.True(read.Exists, "value exists");
                        Check.Equal(PepperX.Core.Enums.ValueTypeEnum.SortedSet, read.ValueType, "geo key reads as a sorted set");
                        Check.Equal("geo", read.EncodingHint, "EncodingHint geo");

                        // A plain sorted-set write after the geo write keeps the value a sorted set; ZADD to a new key has no hint.
                        Check.Equal(":1\r\n", await EngineScript.ExecuteAsync(engine, context, new[] { "ZADD", "z", "1", "a" }, ct).ConfigureAwait(false), "ZADD");
                        ValueReadResult plain = await engine.ValueReadAsync(context, new ValueReadRequest { Key = "z" }, ct).ConfigureAwait(false);
                        Check.True(plain.EncodingHint == null, "plain sorted set has no hint");
                    }
                    finally
                    {
                        if (stack.DataTypes == null && engine is IDisposable d) d.Dispose();
                    }
                }
            });
        }

        #endregion
    }
}
