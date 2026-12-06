namespace PepperX.Core.DataTypes.Geo
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the geospatial commands from their typed results, for RESP2 and RESP3.
    /// The only place these replies are formatted, so both engines reply identically. Coordinates are doubles
    /// (bulk strings in RESP2); distances are bulk strings with four decimals in both protocols, as Redis sends
    /// them.
    /// </summary>
    public static class GeoReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>GEOADD</c>: the count of added (or changed with <c>CH</c>) members.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Add(GeoAddRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>GEOPOS</c>: <c>[longitude, latitude]</c> or a nil array per member.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Position(GeoMembersRequest request, GeoPositionResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Positions.Count);
            foreach (GeoCoordinate? p in result.Positions)
            {
                items.Add(p == null ? CommandReply.NilArray : Coordinates(p.Longitude, p.Latitude));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>GEODIST</c>: the distance as a bulk string with four decimals, or nil.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Distance(GeoDistanceRequest request, GeoDistanceResult result, ReplyProtocolEnum protocol)
        {
            return result.Distance.HasValue ? CommandReply.Bulk(GeoMath.FormatDistance(result.Distance.Value)) : CommandReply.Nil;
        }

        /// <summary>
        /// <c>GEOHASH</c>: an 11-character geohash or nil per member.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Hash(GeoMembersRequest request, GeoHashResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Hashes.Count);
            foreach (string? h in result.Hashes) items.Add(h == null ? CommandReply.Nil : CommandReply.Bulk(h));
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>GEOSEARCH</c>, <c>GEORADIUS</c>, <c>GEORADIUSBYMEMBER</c> (and <c>_RO</c>): members, or with any
        /// <c>WITH*</c> option one array per match of member, distance, hash, and <c>[longitude, latitude]</c>, in
        /// that order, each only when asked.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Search(GeoSearchRequest request, GeoSearchResult result, ReplyProtocolEnum protocol)
        {
            bool extended = request.WithDistance || request.WithHash || request.WithCoordinates;
            List<CommandReply> items = new List<CommandReply>(result.Items.Count);
            foreach (GeoSearchItem item in result.Items)
            {
                if (!extended)
                {
                    items.Add(CommandReply.Bulk(item.Member));
                    continue;
                }
                List<CommandReply> parts = new List<CommandReply>(4);
                parts.Add(CommandReply.Bulk(item.Member));
                if (request.WithDistance) parts.Add(CommandReply.Bulk(GeoMath.FormatDistance(item.Distance)));
                if (request.WithHash) parts.Add(CommandReply.Int(item.Hash));
                if (request.WithCoordinates) parts.Add(Coordinates(item.Longitude, item.Latitude));
                items.Add(CommandReply.Arr(parts));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>GEOSEARCHSTORE</c> and the <c>STORE</c>/<c>STOREDIST</c> forms: the count stored.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SearchStore(GeoSearchStoreRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        #endregion

        #region Private-Methods

        private static CommandReply Coordinates(double longitude, double latitude)
        {
            return CommandReply.Arr(CommandReply.Dbl(longitude), CommandReply.Dbl(latitude));
        }

        #endregion
    }
}
