namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Text;

    /// <summary>
    /// ASCII helpers for command names and arguments read off the wire, without allocating. Stateless and thread-safe.
    /// </summary>
    public static class RespAscii
    {
        /// <summary>
        /// Whether bytes equal a lowercase ASCII word, ignoring the bytes' case.
        /// </summary>
        /// <param name="bytes">Bytes from the wire.</param>
        /// <param name="lower">Lowercase ASCII word.</param>
        /// <returns>True when equal.</returns>
        public static bool Is(ReadOnlySpan<byte> bytes, string lower)
        {
            if (bytes.Length != lower.Length) return false;
            for (int i = 0; i < bytes.Length; i++)
            {
                int b = bytes[i];
                if (b >= 'A' && b <= 'Z') b += 32;
                if (b != lower[i]) return false;
            }

            return true;
        }

        /// <summary>
        /// Whether bytes start with an ASCII prefix (case-sensitive).
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <param name="prefix">Prefix.</param>
        /// <returns>True when they start with it.</returns>
        public static bool StartsWith(ReadOnlySpan<byte> bytes, string prefix)
        {
            if (bytes.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
            {
                if (bytes[i] != prefix[i]) return false;
            }

            return true;
        }

        /// <summary>
        /// Decode bytes as UTF-8.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Text.</returns>
        public static string Text(ReadOnlySpan<byte> bytes)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>
        /// A command name fit for an error message: uppercase, at most 64 characters, printable ASCII only.
        /// </summary>
        /// <param name="bytes">Name bytes.</param>
        /// <returns>The name.</returns>
        public static string Display(ReadOnlySpan<byte> bytes)
        {
            int length = Math.Min(bytes.Length, 64);
            StringBuilder sb = new StringBuilder(length);
            for (int i = 0; i < length; i++)
            {
                int b = bytes[i];
                if (b >= 'a' && b <= 'z') b -= 32;
                sb.Append(b >= 33 && b <= 126 ? (char)b : '?');
            }

            return sb.ToString();
        }

        /// <summary>
        /// Text for an audit record, as sent except that anything outside printable ASCII becomes <c>?</c>.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <param name="maxLength">Longest result, in characters.</param>
        /// <returns>The text. Never null.</returns>
        public static string Printable(ReadOnlySpan<byte> bytes, int maxLength)
        {
            int length = Math.Min(bytes.Length, maxLength);
            StringBuilder sb = new StringBuilder(length);
            for (int i = 0; i < length; i++) sb.Append(bytes[i] >= 33 && bytes[i] <= 126 ? (char)bytes[i] : '?');
            return sb.ToString();
        }

        /// <summary>
        /// Parse a decimal integer.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when the bytes are an optional minus sign and 1 to 18 digits.</returns>
        public static bool TryParseInt64(ReadOnlySpan<byte> bytes, out long value)
        {
            value = 0;
            if (bytes.Length == 0 || bytes.Length > 19) return false;
            int i = 0;
            bool negative = bytes[0] == '-';
            if (negative)
            {
                if (bytes.Length == 1) return false;
                i = 1;
            }

            for (; i < bytes.Length; i++)
            {
                int d = bytes[i] - '0';
                if (d < 0 || d > 9) return false;
                value = value * 10 + d;
            }

            if (negative) value = -value;
            return true;
        }
    }
}
