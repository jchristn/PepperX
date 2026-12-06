namespace PepperX.Core.Helpers
{
    using System;

    /// <summary>
    /// Values of <c>EncodingHint</c>: how a value of a reported type is being used, where PepperX can tell.
    /// Hints are informational (dashboard and documentation); <c>TYPE</c> and <c>ValueType</c> report what Redis
    /// reports, so a HyperLogLog is a <c>String</c> and a geo key is a <c>SortedSet</c>.
    /// </summary>
    public static class ValueEncodingHints
    {
        /// <summary>
        /// A string that starts with Redis's <c>HYLL</c> HyperLogLog header.
        /// </summary>
        public const string HyperLogLog = "hyperloglog";

        /// <summary>
        /// A sorted set last written by a <c>GEO*</c> command.
        /// </summary>
        public const string Geo = "geo";

        /// <summary>
        /// A string modified in place (<c>APPEND</c>, <c>SETRANGE</c>, <c>SETBIT</c>, <c>BITFIELD</c>) on an existing
        /// value, which Redis then holds in its <c>raw</c> encoding (Durable mode reports it in <c>OBJECT ENCODING</c>).
        /// </summary>
        public const string RawString = "raw";

        /// <summary>
        /// A hash that has grown past Redis's listpack limits and so holds the <c>hashtable</c> encoding for good, as in
        /// Redis (Durable mode reports it in <c>OBJECT ENCODING</c>).
        /// </summary>
        public const string Hashtable = "hashtable";

        /// <summary>
        /// A set that has held the <c>listpack</c> encoding, so Redis no longer reports <c>intset</c> for it (Durable
        /// encoding state, M10-06; a set past the listpack limits holds <see cref="Hashtable"/>).
        /// </summary>
        public const string Listpack = "listpack";

        /// <summary>
        /// A list held as a <c>quicklist</c> (Durable encoding state, M10-06).
        /// </summary>
        public const string Quicklist = "quicklist";

        /// <summary>
        /// A sorted set that has held the <c>btree</c> encoding (Durable encoding state, M10-06).
        /// </summary>
        public const string Btree = "btree";

        /// <summary>
        /// A geo key (<see cref="Geo"/>) that has held the <c>btree</c> encoding (Durable encoding state, M10-06).
        /// </summary>
        public const string GeoBtree = "geo-btree";

        /// <summary>
        /// Whether a hint is one PepperX produces.
        /// </summary>
        /// <param name="hint">Hint, or null.</param>
        /// <returns>True for null or a known hint.</returns>
        public static bool IsKnown(string? hint)
        {
            return hint == null
                || String.Equals(hint, HyperLogLog, StringComparison.Ordinal)
                || String.Equals(hint, Geo, StringComparison.Ordinal)
                || String.Equals(hint, RawString, StringComparison.Ordinal)
                || String.Equals(hint, Hashtable, StringComparison.Ordinal)
                || String.Equals(hint, Listpack, StringComparison.Ordinal)
                || String.Equals(hint, Quicklist, StringComparison.Ordinal)
                || String.Equals(hint, Btree, StringComparison.Ordinal)
                || String.Equals(hint, GeoBtree, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether a hint marks a geo key.
        /// </summary>
        /// <param name="hint">Hint, or null.</param>
        /// <returns>True for <see cref="Geo"/> and <see cref="GeoBtree"/>.</returns>
        public static bool IsGeo(string? hint)
        {
            return String.Equals(hint, Geo, StringComparison.Ordinal) || String.Equals(hint, GeoBtree, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether a hint records that a sorted set has held the <c>btree</c> encoding.
        /// </summary>
        /// <param name="hint">Hint, or null.</param>
        /// <returns>True for <see cref="Btree"/> and <see cref="GeoBtree"/>.</returns>
        public static bool IsBtree(string? hint)
        {
            return String.Equals(hint, Btree, StringComparison.Ordinal) || String.Equals(hint, GeoBtree, StringComparison.Ordinal);
        }

        /// <summary>
        /// The hint as metadata and value reads show it: the informational hints (<see cref="HyperLogLog"/>,
        /// <see cref="Geo"/>, <see cref="RawString"/>), without the encoding state Durable mode keeps for
        /// <c>OBJECT ENCODING</c>, which Memory mode keeps on the value instead.
        /// </summary>
        /// <param name="hint">Stored hint, or null.</param>
        /// <returns>Shown hint, or null.</returns>
        public static string? Public(string? hint)
        {
            if (IsGeo(hint)) return Geo;
            if (String.Equals(hint, HyperLogLog, StringComparison.Ordinal) || String.Equals(hint, RawString, StringComparison.Ordinal)) return hint;
            return null;
        }
    }
}
