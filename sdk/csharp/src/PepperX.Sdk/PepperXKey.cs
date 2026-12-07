namespace PepperX.Sdk
{
    using System;
    using System.Text;

    /// <summary>
    /// Helpers for keys as bytes. A PepperX key is an arbitrary byte string, as in Redis, and <c>""</c> is a valid key.
    /// JSON carries a key as <c>Key</c> (text) when its bytes are valid UTF-8, and otherwise as <c>Key</c> null plus
    /// <c>KeyBase64</c> (standard base64). REST object routes take <c>?key=</c> for text and <c>?keyBase64=</c> for
    /// bytes that are not valid UTF-8.
    /// </summary>
    public static class PepperXKey
    {
        #region Private-Members

        private static readonly UTF8Encoding _StrictUtf8 = new UTF8Encoding(false, true);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the bytes are valid UTF-8, so the key travels as text. The empty key is text.
        /// </summary>
        /// <param name="key">Key bytes.</param>
        /// <returns>True when the key is text.</returns>
        public static bool IsText(byte[] key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return System.Text.Unicode.Utf8.IsValid(key);
        }

        /// <summary>
        /// The key as text, or null when its bytes are not valid UTF-8.
        /// </summary>
        /// <param name="key">Key bytes.</param>
        /// <returns>The text, or null.</returns>
        public static string? ToText(byte[] key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return IsText(key) ? _StrictUtf8.GetString(key) : null;
        }

        /// <summary>
        /// The UTF-8 bytes of a text key.
        /// </summary>
        /// <param name="key">Text key.</param>
        /// <returns>The bytes.</returns>
        public static byte[] ToBytes(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return _StrictUtf8.GetBytes(key);
        }

        /// <summary>
        /// Standard base64 of the key bytes.
        /// </summary>
        /// <param name="key">Key bytes.</param>
        /// <returns>The base64 text.</returns>
        public static string ToBase64(byte[] key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return Convert.ToBase64String(key);
        }

        /// <summary>
        /// Decode base64 in the standard or URL-safe alphabet, with or without padding.
        /// </summary>
        /// <param name="value">The base64 text.</param>
        /// <returns>The bytes.</returns>
        /// <exception cref="FormatException">The text is not base64.</exception>
        public static byte[] FromBase64(string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            string normalized = value.Trim().Replace('-', '+').Replace('_', '/');
            int remainder = normalized.Length % 4;
            if (remainder == 1) throw new FormatException("The key is not valid base64.");
            if (remainder > 0) normalized += new string('=', 4 - remainder);
            return Convert.FromBase64String(normalized);
        }

        /// <summary>
        /// The key bytes from the JSON pair <c>Key</c> and <c>KeyBase64</c>: <c>KeyBase64</c> when present, otherwise
        /// the UTF-8 bytes of <c>Key</c>, otherwise null.
        /// </summary>
        /// <param name="key">The <c>Key</c> field.</param>
        /// <param name="keyBase64">The <c>KeyBase64</c> field.</param>
        /// <returns>The bytes, or null when both are null.</returns>
        public static byte[]? FromWire(string? key, string? keyBase64)
        {
            if (keyBase64 != null) return FromBase64(keyBase64);
            if (key != null) return ToBytes(key);
            return null;
        }

        /// <summary>
        /// Split key bytes into the JSON pair: text keys set <paramref name="key"/> and leave
        /// <paramref name="keyBase64"/> null; other keys set <paramref name="keyBase64"/> and leave
        /// <paramref name="key"/> null. A null key leaves both null.
        /// </summary>
        /// <param name="bytes">Key bytes, or null.</param>
        /// <param name="key">The <c>Key</c> field.</param>
        /// <param name="keyBase64">The <c>KeyBase64</c> field.</param>
        public static void ToWire(byte[]? bytes, out string? key, out string? keyBase64)
        {
            key = null;
            keyBase64 = null;
            if (bytes == null) return;
            key = ToText(bytes);
            if (key == null) keyBase64 = ToBase64(bytes);
        }

        /// <summary>
        /// The query parameter that addresses the key on a REST object route, already escaped:
        /// <c>key=...</c> for text, <c>keyBase64=...</c> otherwise.
        /// </summary>
        /// <param name="key">Key bytes.</param>
        /// <returns>The parameter.</returns>
        public static string QueryParameter(byte[] key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            string? text = ToText(key);
            if (text != null) return QueryParameter(text);
            return "keyBase64=" + Uri.EscapeDataString(ToBase64(key));
        }

        /// <summary>
        /// The query parameter that addresses a text key on a REST object route, already escaped.
        /// </summary>
        /// <param name="key">Text key.</param>
        /// <returns>The parameter.</returns>
        public static string QueryParameter(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return "key=" + Uri.EscapeDataString(key);
        }

        /// <summary>
        /// A display form for logs and messages: text keys as they are, the empty key as <c>""</c>, and other keys
        /// in redis-cli quoted form, for example <c>"\xff\x00abc"</c>.
        /// </summary>
        /// <param name="key">Key bytes, or null.</param>
        /// <returns>The display text; <c>(null)</c> for null.</returns>
        public static string Display(byte[]? key)
        {
            if (key == null) return "(null)";
            if (key.Length == 0) return "\"\"";
            string? text = ToText(key);
            return text ?? Quote(key);
        }

        /// <summary>
        /// A display form of the JSON pair <c>Key</c> and <c>KeyBase64</c>; see <see cref="Display(byte[])"/>.
        /// </summary>
        /// <param name="key">The <c>Key</c> field.</param>
        /// <param name="keyBase64">The <c>KeyBase64</c> field.</param>
        /// <returns>The display text.</returns>
        public static string Display(string? key, string? keyBase64)
        {
            if (keyBase64 == null && key != null) return key.Length == 0 ? "\"\"" : key;
            try
            {
                return Display(FromWire(key, keyBase64));
            }
            catch (FormatException)
            {
                return "(invalid base64)";
            }
        }

        /// <summary>
        /// The redis-cli quoted form of any bytes: printable ASCII as is, <c>\"</c>, <c>\\</c>, <c>\n</c>, <c>\r</c>,
        /// <c>\t</c>, <c>\a</c>, <c>\b</c>, and <c>\xHH</c> for every other byte, in double quotes.
        /// </summary>
        /// <param name="bytes">The bytes.</param>
        /// <returns>The quoted text.</returns>
        public static string Quote(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            StringBuilder sb = new StringBuilder(bytes.Length + 2);
            sb.Append('"');
            foreach (byte b in bytes)
            {
                switch (b)
                {
                    case (byte)'\\': sb.Append("\\\\"); break;
                    case (byte)'"': sb.Append("\\\""); break;
                    case (byte)'\n': sb.Append("\\n"); break;
                    case (byte)'\r': sb.Append("\\r"); break;
                    case (byte)'\t': sb.Append("\\t"); break;
                    case 0x07: sb.Append("\\a"); break;
                    case 0x08: sb.Append("\\b"); break;
                    default:
                        if (b >= 0x20 && b <= 0x7e) sb.Append((char)b);
                        else sb.Append("\\x").Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        #endregion
    }
}
