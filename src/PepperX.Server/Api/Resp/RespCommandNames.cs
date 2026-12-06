namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Text;

    /// <summary>
    /// Upper-case command names without allocating for names seen before: the pump names every command for
    /// telemetry and dispatch, and decoding and upper-casing a new string per command was a measurable share of
    /// the Memory-mode allocation per operation (M21).
    /// </summary>
    internal static class RespCommandNames
    {
        #region Private-Members

        private static readonly ConcurrentDictionary<string, string> _Names = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _Lookup = _Names.GetAlternateLookup<ReadOnlySpan<char>>();
        private static int _MaxCached = 4096;
        private static int _MaxNameLength = 64;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The upper-case form of a command name's bytes (ASCII letters upper-cased; other bytes decoded as UTF-8).
        /// </summary>
        /// <param name="name">Name bytes.</param>
        /// <returns>Upper-case name.</returns>
        internal static string Upper(byte[] name)
        {
            if (name == null || name.Length == 0) return String.Empty;
            if (name.Length > _MaxNameLength) return Encoding.UTF8.GetString(name).ToUpperInvariant();

            Span<char> chars = stackalloc char[name.Length];
            for (int i = 0; i < name.Length; i++)
            {
                byte b = name[i];
                if (b >= 0x80) return Encoding.UTF8.GetString(name).ToUpperInvariant();
                chars[i] = (char)(b >= (byte)'a' && b <= (byte)'z' ? b - 32 : b);
            }

            if (_Lookup.TryGetValue(chars, out string? cached)) return cached;
            string created = new string(chars);
            if (_Names.Count < _MaxCached) _Names.TryAdd(created, created);
            return created;
        }

        #endregion
    }
}
