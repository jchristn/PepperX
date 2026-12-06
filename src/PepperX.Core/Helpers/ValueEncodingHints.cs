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
        /// Whether a hint is one PepperX produces.
        /// </summary>
        /// <param name="hint">Hint, or null.</param>
        /// <returns>True for null or a known hint.</returns>
        public static bool IsKnown(string? hint)
        {
            return hint == null
                || String.Equals(hint, HyperLogLog, StringComparison.Ordinal)
                || String.Equals(hint, Geo, StringComparison.Ordinal);
        }
    }
}
