namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// Base64url without padding (RFC 4648 section 5).
    /// </summary>
    public static class Base64Url
    {
        /// <summary>
        /// Encode bytes.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <returns>Text.</returns>
        public static string Encode(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>
        /// Decode text.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Bytes, or null when the text is not base64url.</returns>
        public static byte[]? TryDecode(string? text)
        {
            if (text == null) return null;
            foreach (char c in text)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return null;
            }

            string s = text.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2:
                    s += "==";
                    break;
                case 3:
                    s += "=";
                    break;
                case 1:
                    return null;
            }

            try
            {
                return Convert.FromBase64String(s);
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
