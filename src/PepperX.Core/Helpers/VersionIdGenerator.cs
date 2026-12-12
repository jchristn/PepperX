namespace PepperX.Core.Helpers
{
    using System;
    using System.Security.Cryptography;

    /// <summary>
    /// Generates object version IDs (D6): 32-character, URL-safe strings of lowercase letters and digits, K-sortable
    /// (a version generated later sorts after one generated earlier, by ordinal comparison), unique across a node
    /// cluster, and never equal to the reserved <see cref="Constants.NullVersionId"/>. The first
    /// <see cref="TimeLength"/> characters are the Unix time in milliseconds in base 36; the rest are random. Within
    /// one process the generator is strictly increasing even when many IDs share a millisecond or the clock steps
    /// back. Thread-safe.
    /// </summary>
    public static class VersionIdGenerator
    {
        #region Public-Members

        /// <summary>
        /// The characters a version ID is made of, in ordinal order: digits then lowercase letters.
        /// </summary>
        public const string Alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";

        /// <summary>
        /// Number of leading characters that encode the time (Unix milliseconds, base 36): 10, enough until the
        /// year 5188.
        /// </summary>
        public const int TimeLength = 10;

        #endregion

        #region Private-Members

        private static readonly object _Sync = new object();
        private static string _Last = String.Empty;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Generate a version ID.
        /// </summary>
        /// <returns>A 32-character version ID that sorts after every version ID this process generated before.</returns>
        public static string Generate()
        {
            return Generate(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        /// <summary>
        /// Generate a version ID for a given time, still strictly after every version ID this process generated
        /// before (a time earlier than the last one yields the last one's successor). Intended for tests.
        /// </summary>
        /// <param name="unixMilliseconds">Unix time in milliseconds. Zero or greater.</param>
        /// <returns>A 32-character version ID.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="unixMilliseconds"/> is negative.</exception>
        public static string Generate(long unixMilliseconds)
        {
            if (unixMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(unixMilliseconds));

            char[] chars = new char[Constants.VersionIdLength];
            WriteTime(chars, unixMilliseconds);
            for (int i = TimeLength; i < chars.Length; i++)
            {
                chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }

            string drawn = new string(chars);
            lock (_Sync)
            {
                string id = drawn;
                if (String.CompareOrdinal(id, _Last) <= 0) id = Successor(_Last);
                _Last = id;
                return id;
            }
        }

        /// <summary>
        /// Determine whether a string has the shape of a generated version ID: exactly 32 characters, each a digit or
        /// a lowercase letter. The reserved <see cref="Constants.NullVersionId"/> is not a generated ID.
        /// </summary>
        /// <param name="versionId">Candidate.</param>
        /// <returns>True when the value is a well-formed generated version ID.</returns>
        public static bool IsValid(string? versionId)
        {
            if (versionId == null || versionId.Length != Constants.VersionIdLength) return false;
            foreach (char c in versionId)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z'))) return false;
            }
            return true;
        }

        /// <summary>
        /// Determine whether a version ID names the <c>null</c> version (<see cref="Constants.NullVersionId"/>).
        /// </summary>
        /// <param name="versionId">Version ID.</param>
        /// <returns>True for exactly <c>"null"</c>.</returns>
        public static bool IsNullVersion(string? versionId)
        {
            return String.Equals(versionId, Constants.NullVersionId, StringComparison.Ordinal);
        }

        /// <summary>
        /// The Unix time in milliseconds encoded in a generated version ID.
        /// </summary>
        /// <param name="versionId">A generated version ID.</param>
        /// <returns>Unix milliseconds.</returns>
        /// <exception cref="ArgumentException"><paramref name="versionId"/> is not a generated version ID.</exception>
        public static long GetUnixMilliseconds(string versionId)
        {
            if (!IsValid(versionId)) throw new ArgumentException("Not a generated version ID.", nameof(versionId));
            long value = 0;
            for (int i = 0; i < TimeLength; i++) value = (value * Alphabet.Length) + Alphabet.IndexOf(versionId[i]);
            return value;
        }

        #endregion

        #region Private-Methods

        private static void WriteTime(char[] chars, long value)
        {
            for (int i = TimeLength - 1; i >= 0; i--)
            {
                chars[i] = Alphabet[(int)(value % Alphabet.Length)];
                value /= Alphabet.Length;
            }
        }

        private static string Successor(string last)
        {
            // The next ID in ordinal order: the random tail incremented as a base-36 number, carrying into the time
            // prefix if the tail is all 'z' (which keeps the order and only moves the encoded time by 1 ms).
            char[] chars = last.ToCharArray();
            for (int i = chars.Length - 1; i >= 0; i--)
            {
                int digit = Alphabet.IndexOf(chars[i]);
                if (digit < Alphabet.Length - 1)
                {
                    chars[i] = Alphabet[digit + 1];
                    return new string(chars);
                }
                chars[i] = Alphabet[0];
            }

            // Unreachable for a 10-character time prefix in this millennium.
            throw new InvalidOperationException("Version ID space exhausted.");
        }

        #endregion
    }
}
