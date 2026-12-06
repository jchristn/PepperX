namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Geo.IGeoEngine"/>.
    /// Expectations are the exact RESP3 replies of the reference Redis 8.12.1 (database 15, keys
    /// <c>teng:&lt;case&gt;:&lt;name&gt;</c>), rechecked by T-ENG-000b; engine-only steps say why they are not.
    /// </summary>
    internal static class GeoEngineCases
    {
        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = new EngineCase("T-ENG-106", "GeoAddAsync", "GEOADD stores 52-bit geohash scores with NX, XX, and CH, and validates coordinates");
            c.Reply(":2\r\n", "GEOADD", "teng:106:g", "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania");
            c.Reply("*2\r\n*2\r\n$7\r\nPalermo\r\n,3479099956230698\r\n*2\r\n$7\r\nCatania\r\n,3479447370796909\r\n", "ZRANGE", "teng:106:g", "0", "-1", "WITHSCORES");
            c.Reply(":1\r\n", "GEOADD", "teng:106:g", "NX", "13.4", "38.1", "Palermo", "2.35", "48.85", "Paris");
            c.Reply(":1\r\n", "GEOADD", "teng:106:g", "XX", "CH", "13.4", "38.1", "Palermo", "0", "0", "Nowhere");
            c.Reply(",3479099937378871\r\n", "ZSCORE", "teng:106:g", "Palermo");
            c.Reply(":3\r\n", "ZCARD", "teng:106:g");
            c.Reply("-ERR invalid longitude,latitude pair 200.000000,100.000000\r\n", "GEOADD", "teng:106:g", "200", "100", "x");
            c.Reply("-ERR invalid longitude,latitude pair 10.000000,85.060000\r\n", "GEOADD", "teng:106:g", "10", "85.06", "x");
            c.Reply("-ERR syntax error\r\n", "GEOADD", "teng:106:g", "XX", "NX", "1", "1", "x");
            c.Reply("-ERR wrong number of arguments for 'geoadd' command\r\n", "GEOADD", "teng:106:g", "1", "1");
            c.Reply("-ERR value is not a valid float\r\n", "GEOADD", "teng:106:g", "a", "1", "x");
            c.Reply("+OK\r\n", "SET", "teng:106:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GEOADD", "teng:106:s", "1", "1", "x");
            cases.Add(c);

            c = new EngineCase("T-ENG-107", "GeoPositionAsync", "GEOPOS decodes positions, nil for missing members");
            c.Reply(":2\r\n", "GEOADD", "teng:107:g", "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania");
            c.Reply("*3\r\n*2\r\n,13.361389338970184\r\n,38.1155563954963\r\n*2\r\n,15.087267458438873\r\n,37.50266842333162\r\n_\r\n", "GEOPOS", "teng:107:g", "Palermo", "Catania", "NonExisting");
            c.Reply("*1\r\n_\r\n", "GEOPOS", "teng:107:missing", "a");
            c.Reply(":1\r\n", "ZADD", "teng:107:g", "0", "zero");
            c.Reply("*1\r\n*2\r\n,-179.99999731779099\r\n,-85.05112751263943\r\n", "GEOPOS", "teng:107:g", "zero");
            c.Reply("+OK\r\n", "SET", "teng:107:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GEOPOS", "teng:107:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-108", "GeoDistanceAsync", "GEODIST measures in m, km, mi, and ft, nil for a missing member");
            c.Reply(":2\r\n", "GEOADD", "teng:108:g", "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania");
            c.Reply("$11\r\n166274.1516\r\n", "GEODIST", "teng:108:g", "Palermo", "Catania");
            c.Reply("$8\r\n166.2742\r\n", "GEODIST", "teng:108:g", "Palermo", "Catania", "km");
            c.Reply("$8\r\n103.3182\r\n", "GEODIST", "teng:108:g", "Palermo", "Catania", "MI");
            c.Reply("$11\r\n545518.8700\r\n", "GEODIST", "teng:108:g", "Palermo", "Catania", "ft");
            c.Reply("$6\r\n0.0000\r\n", "GEODIST", "teng:108:g", "Palermo", "Palermo");
            c.Reply("_\r\n", "GEODIST", "teng:108:g", "Palermo", "Nowhere");
            c.Reply("_\r\n", "GEODIST", "teng:108:missing", "a", "b");
            c.Reply("-ERR unsupported unit provided. please use M, KM, FT, MI\r\n", "GEODIST", "teng:108:g", "Palermo", "Catania", "yd");
            c.Reply("+OK\r\n", "SET", "teng:108:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GEODIST", "teng:108:s", "a", "b");
            cases.Add(c);

            c = new EngineCase("T-ENG-109", "GeoHashAsync", "GEOHASH returns 11-character geohashes, nil for missing members");
            c.Reply(":2\r\n", "GEOADD", "teng:109:g", "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania");
            c.Reply("*3\r\n$11\r\nsqc8b49rny0\r\n$11\r\nsqdtr74hyu0\r\n_\r\n", "GEOHASH", "teng:109:g", "Palermo", "Catania", "Nowhere");
            c.Reply("*1\r\n_\r\n", "GEOHASH", "teng:109:missing", "a");
            c.Reply("*0\r\n", "GEOHASH", "teng:109:g");
            c.Reply("+OK\r\n", "SET", "teng:109:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GEOHASH", "teng:109:s", "a");
            cases.Add(c);

            c = new EngineCase("T-ENG-110", "GeoSearchAsync", "GEOSEARCH and the GEORADIUS family search a radius or box with ordering, COUNT, and WITH options");
            c.Reply(":4\r\n", "GEOADD", "teng:110:g", "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania", "12.758489", "38.788135", "edge1", "17.241510", "38.788135", "edge2");
            c.Reply("*2\r\n$7\r\nCatania\r\n$7\r\nPalermo\r\n", "GEOSEARCH", "teng:110:g", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "ASC");
            c.Reply("*2\r\n*4\r\n$7\r\nPalermo\r\n$8\r\n190.4424\r\n:3479099956230698\r\n*2\r\n,13.361389338970184\r\n,38.1155563954963\r\n*4\r\n$7\r\nCatania\r\n$7\r\n56.4413\r\n:3479447370796909\r\n*2\r\n,15.087267458438873\r\n,37.50266842333162\r\n", "GEOSEARCH", "teng:110:g", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "DESC", "WITHCOORD", "WITHDIST", "WITHHASH");
            c.Reply("*2\r\n*2\r\n$7\r\nPalermo\r\n$6\r\n0.0000\r\n*2\r\n$5\r\nedge1\r\n$7\r\n91.4007\r\n", "GEOSEARCH", "teng:110:g", "FROMMEMBER", "Palermo", "BYBOX", "400", "400", "km", "ASC", "COUNT", "2", "WITHDIST");
            c.Reply("*4\r\n$7\r\nCatania\r\n$7\r\nPalermo\r\n$5\r\nedge2\r\n$5\r\nedge1\r\n", "GEOSEARCH", "teng:110:g", "FROMLONLAT", "15", "37", "BYBOX", "400", "400", "km", "ASC");
            c.Reply("*2\r\n*2\r\n$7\r\nCatania\r\n$7\r\n56.4413\r\n*2\r\n$7\r\nPalermo\r\n$8\r\n190.4424\r\n", "GEORADIUS", "teng:110:g", "15", "37", "200", "km", "WITHDIST", "ASC");
            c.Reply("*3\r\n$7\r\nPalermo\r\n$5\r\nedge1\r\n$7\r\nCatania\r\n", "GEORADIUSBYMEMBER", "teng:110:g", "Palermo", "200", "km", "ASC");
            c.Reply("*1\r\n$7\r\nCatania\r\n", "GEORADIUS_RO", "teng:110:g", "15", "37", "100", "km");
            c.Reply("*1\r\n*2\r\n$7\r\nCatania\r\n*2\r\n,15.087267458438873\r\n,37.50266842333162\r\n", "GEORADIUSBYMEMBER_RO", "teng:110:g", "Catania", "100", "km", "WITHCOORD");
            c.Reply("*0\r\n", "GEOSEARCH", "teng:110:missing", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km");
            c.Reply("-ERR could not decode requested zset member\r\n", "GEOSEARCH", "teng:110:g", "FROMMEMBER", "Nowhere", "BYRADIUS", "200", "km");
            c.Reply("-ERR COUNT must be > 0\r\n", "GEOSEARCH", "teng:110:g", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "COUNT", "0");
            c.Reply("-ERR wrong number of arguments for 'geosearch' command\r\n", "GEOSEARCH", "teng:110:g", "FROMLONLAT", "15", "37");
            c.Reply("+OK\r\n", "SET", "teng:110:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GEOSEARCH", "teng:110:s", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km");
            cases.Add(c);

            c = new EngineCase("T-ENG-111", "GeoSearchStoreAsync", "GEOSEARCHSTORE and GEORADIUS STORE store members with geohash scores or with STOREDIST distances");
            c.Reply(":2\r\n", "GEOADD", "teng:111:g", "13.361389", "38.115556", "Palermo", "15.087269", "37.502669", "Catania");
            c.Reply(":2\r\n", "GEOSEARCHSTORE", "teng:111:d", "teng:111:g", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "ASC");
            c.Reply("*2\r\n*2\r\n$7\r\nPalermo\r\n,3479099956230698\r\n*2\r\n$7\r\nCatania\r\n,3479447370796909\r\n", "ZRANGE", "teng:111:d", "0", "-1", "WITHSCORES");
            c.Reply(":1\r\n", "GEOSEARCHSTORE", "teng:111:d", "teng:111:g", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "ASC", "COUNT", "1", "STOREDIST");
            c.Reply("*1\r\n*2\r\n$7\r\nCatania\r\n,56.4412578701582\r\n", "ZRANGE", "teng:111:d", "0", "-1", "WITHSCORES");
            c.Reply(":2\r\n", "GEORADIUS", "teng:111:g", "15", "37", "200", "km", "STORE", "teng:111:d2");
            c.Reply("*2\r\n*2\r\n$7\r\nPalermo\r\n,3479099956230698\r\n*2\r\n$7\r\nCatania\r\n,3479447370796909\r\n", "ZRANGE", "teng:111:d2", "0", "-1", "WITHSCORES");
            c.Reply(":2\r\n", "GEORADIUSBYMEMBER", "teng:111:g", "Palermo", "300", "km", "STOREDIST", "teng:111:d3");
            c.Reply("*2\r\n*2\r\n$7\r\nPalermo\r\n,0\r\n*2\r\n$7\r\nCatania\r\n,166.27415156960032\r\n", "ZRANGE", "teng:111:d3", "0", "-1", "WITHSCORES");
            c.Reply(":0\r\n", "GEOSEARCHSTORE", "teng:111:d", "teng:111:g", "FROMLONLAT", "0", "0", "BYRADIUS", "1", "km");
            c.Reply(":0\r\n", "EXISTS", "teng:111:d");
            c.Reply("-ERR STORE option in GEORADIUS is not compatible with WITHDIST, WITHHASH and WITHCOORD options\r\n", "GEORADIUS", "teng:111:g", "15", "37", "200", "km", "WITHDIST", "STORE", "teng:111:d");
            c.Reply("+OK\r\n", "SET", "teng:111:s", "v");
            c.Reply("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", "GEOSEARCHSTORE", "teng:111:d", "teng:111:s", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km");
            cases.Add(c);
        }
    }
}
