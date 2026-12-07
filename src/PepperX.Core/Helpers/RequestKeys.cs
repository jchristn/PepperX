namespace PepperX.Core.Helpers
{
    using System;
    using System.Text;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Resolves the key a request names on the text protocols (M24.6 and its contract clarifications). A request may
    /// name its key in several places: REST <c>?key=</c> and <c>?keyBase64=</c>, a body's <c>Key</c> and
    /// <c>KeyBase64</c>, and the WebSocket envelope's <c>Key</c> and <c>KeyBase64</c>. A null source is absent; every
    /// source given must name the same bytes, otherwise the request is refused (400). <c>KeyBase64</c> takes the
    /// standard or URL-safe alphabet, padding optional, and <c>""</c> is the empty key. This type is thread-safe.
    /// </summary>
    public static class RequestKeys
    {
        #region Public-Members

        /// <summary>
        /// The message when two key sources of one request name different keys.
        /// </summary>
        public static string DisagreeMessage => "The request names its key in more than one place (key, keyBase64, Key, KeyBase64) and they differ; send one of them.";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Decode a <c>KeyBase64</c> value to the key string.
        /// </summary>
        /// <param name="keyBase64">Base64 text, or null.</param>
        /// <param name="field">Field name for the error message, for example <c>KeyBase64</c> or <c>Watch[0].KeyBase64</c>.</param>
        /// <returns>The key, or null when <paramref name="keyBase64"/> is null.</returns>
        /// <exception cref="ArgumentException">The value is not valid base64.</exception>
        public static string? FromBase64(string? keyBase64, string field)
        {
            if (keyBase64 == null) return null;
            if (!RedisKeyCodec.TryFromBase64(keyBase64, out string? key)) throw new ArgumentException(field + " is not valid base64 (standard or URL-safe alphabet, padding optional).");
            return key;
        }

        /// <summary>
        /// Combine two key sources: either may be null (absent); when both are given they must be equal.
        /// </summary>
        /// <param name="first">First source.</param>
        /// <param name="second">Second source.</param>
        /// <returns>The key, or null when both are absent.</returns>
        /// <exception cref="ArgumentException">The two sources name different keys.</exception>
        public static string? Merge(string? first, string? second)
        {
            if (first == null) return second;
            if (second == null) return first;
            if (!String.Equals(first, second, StringComparison.Ordinal)) throw new ArgumentException(DisagreeMessage);
            return first;
        }

        /// <summary>
        /// Resolve a <c>Key</c> and <c>KeyBase64</c> pair.
        /// </summary>
        /// <param name="key">The <c>Key</c> value, or null.</param>
        /// <param name="keyBase64">The <c>KeyBase64</c> value, or null.</param>
        /// <param name="where">Prefix for the base64 field name in error messages, for example <c>Watch[0].</c>; may be empty.</param>
        /// <returns>The key, or null when neither is given.</returns>
        /// <exception cref="ArgumentException"><paramref name="keyBase64"/> is not valid base64, or the two differ.</exception>
        public static string? Resolve(string? key, string? keyBase64, string where = "")
        {
            return Merge(key, FromBase64(keyBase64, (where ?? String.Empty) + "KeyBase64"));
        }

        /// <summary>
        /// Find a parameter in a raw (undecoded) query string.
        /// </summary>
        /// <param name="query">The query string, with or without the leading <c>?</c>; may be null.</param>
        /// <param name="name">Parameter name, compared without regard to case.</param>
        /// <returns>The raw value (empty for <c>name</c> or <c>name=</c>), or null when absent. The first occurrence wins.</returns>
        public static string? RawQueryValue(string? query, string name)
        {
            if (String.IsNullOrEmpty(query) || String.IsNullOrEmpty(name)) return null;
            int start = query[0] == '?' ? 1 : 0;
            while (start <= query.Length)
            {
                int end = query.IndexOf('&', start);
                if (end < 0) end = query.Length;
                int eq = query.IndexOf('=', start, end - start);
                int nameEnd = eq < 0 ? end : eq;
                if (nameEnd - start == name.Length && String.Compare(query, start, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    return eq < 0 ? String.Empty : query.Substring(eq + 1, end - eq - 1);
                }
                start = end + 1;
            }
            return null;
        }

        /// <summary>
        /// Percent-decode a raw query value to octets, so <c>%FF</c> is the byte 0xFF, and decode the octets through
        /// <see cref="RedisKeyCodec"/>. A literal non-ASCII character in the raw value contributes its UTF-8 bytes.
        /// </summary>
        /// <param name="raw">Raw value.</param>
        /// <param name="plusIsSpace">True to read <c>+</c> as a space (form encoding, used for <c>key</c>); false to keep it
        /// (used for <c>keyBase64</c>, whose alphabet contains <c>+</c>).</param>
        /// <returns>The key string.</returns>
        /// <exception cref="ArgumentException">A <c>%</c> is not followed by two hexadecimal digits.</exception>
        public static string PercentDecodeKey(string raw, bool plusIsSpace)
        {
            return RedisKeyCodec.Decode(PercentDecode(raw, plusIsSpace));
        }

        /// <summary>
        /// Percent-decode a raw query value to octets.
        /// </summary>
        /// <param name="raw">Raw value.</param>
        /// <param name="plusIsSpace">True to read <c>+</c> as a space.</param>
        /// <returns>The octets.</returns>
        /// <exception cref="ArgumentException">A <c>%</c> is not followed by two hexadecimal digits.</exception>
        public static byte[] PercentDecode(string raw, bool plusIsSpace)
        {
            if (raw == null) throw new ArgumentNullException(nameof(raw));
            byte[] bytes = new byte[Encoding.UTF8.GetByteCount(raw)];
            int n = 0;
            Span<byte> one = stackalloc byte[4];
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '%')
                {
                    if (i + 2 >= raw.Length || !IsHex(raw[i + 1]) || !IsHex(raw[i + 2]))
                        throw new ArgumentException("The query has a '%' that is not followed by two hexadecimal digits.");
                    bytes[n++] = (byte)((Hex(raw[i + 1]) << 4) | Hex(raw[i + 2]));
                    i += 2;
                }
                else if (c == '+' && plusIsSpace)
                {
                    bytes[n++] = (byte)' ';
                }
                else if (c < 0x80)
                {
                    bytes[n++] = (byte)c;
                }
                else
                {
                    int len = Char.IsHighSurrogate(c) && i + 1 < raw.Length ? 2 : 1;
                    int written = Encoding.UTF8.GetBytes(raw.AsSpan(i, len), one);
                    one.Slice(0, written).CopyTo(bytes.AsSpan(n));
                    n += written;
                    i += len - 1;
                }
            }
            if (n == bytes.Length) return bytes;
            byte[] result = new byte[n];
            Array.Copy(bytes, result, n);
            return result;
        }

        #endregion

        #region Private-Methods

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        private static int Hex(char c)
        {
            if (c <= '9') return c - '0';
            if (c <= 'F') return c - 'A' + 10;
            return c - 'a' + 10;
        }

        #endregion
    }
}
