namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// Decodes RFC 2047 encoded header values. A REST read sends a user metadata value that is not printable
    /// US-ASCII as <c>=?UTF-8?B?...?=</c>, as the S3 API and Amazon S3 do.
    /// </summary>
    internal static class Rfc2047
    {
        #region Internal-Methods

        /// <summary>
        /// The text of a value that is wholly RFC 2047 encoded words (<c>B</c> or <c>Q</c>, in UTF-8, US-ASCII, or
        /// ISO-8859-1, separated by whitespace). Any other value, including a malformed one, is returned unchanged.
        /// </summary>
        /// <param name="value">Header value, or null.</param>
        /// <returns>The decoded value, the value unchanged, or null for null.</returns>
        internal static string? Decode(string? value)
        {
            if (value == null) return null;
            string trimmed = value.Trim();
            if (!trimmed.StartsWith("=?", StringComparison.Ordinal) || !trimmed.EndsWith("?=", StringComparison.Ordinal)) return value;
            StringBuilder decoded = new StringBuilder();
            int position = 0;
            while (position < trimmed.Length)
            {
                if (position > 0)
                {
                    int start = position;
                    while (position < trimmed.Length && (trimmed[position] == ' ' || trimmed[position] == '\t')) position++;
                    if (position == start || position >= trimmed.Length) return value;
                }

                string? word = DecodeWord(trimmed, ref position);
                if (word == null) return value;
                decoded.Append(word);
            }

            return decoded.ToString();
        }

        #endregion

        #region Private-Methods

        private static string? DecodeWord(string text, ref int position)
        {
            if (String.CompareOrdinal(text, position, "=?", 0, 2) != 0) return null;
            int charsetEnd = text.IndexOf('?', position + 2);
            if (charsetEnd < 0 || charsetEnd + 2 >= text.Length || text[charsetEnd + 2] != '?') return null;
            int textEnd = text.IndexOf("?=", charsetEnd + 3, StringComparison.Ordinal);
            if (textEnd < 0) return null;
            string charset = text.Substring(position + 2, charsetEnd - position - 2);
            int language = charset.IndexOf('*');
            if (language >= 0) charset = charset.Substring(0, language);
            char mode = Char.ToUpperInvariant(text[charsetEnd + 1]);
            string encoded = text.Substring(charsetEnd + 3, textEnd - charsetEnd - 3);
            position = textEnd + 2;

            Encoding encoding;
            if (String.Equals(charset, "UTF-8", StringComparison.OrdinalIgnoreCase)) encoding = new UTF8Encoding(false, true);
            else if (String.Equals(charset, "US-ASCII", StringComparison.OrdinalIgnoreCase)) encoding = Encoding.ASCII;
            else if (String.Equals(charset, "ISO-8859-1", StringComparison.OrdinalIgnoreCase)) encoding = Encoding.Latin1;
            else return null;

            try
            {
                byte[] bytes;
                if (mode == 'B') bytes = Convert.FromBase64String(encoded);
                else if (mode == 'Q') bytes = QDecode(encoded);
                else return null;
                return encoding.GetString(bytes);
            }
            catch (FormatException)
            {
                return null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static byte[] QDecode(string encoded)
        {
            List<byte> bytes = new List<byte>(encoded.Length);
            for (int i = 0; i < encoded.Length; i++)
            {
                char c = encoded[i];
                if (c == '_') bytes.Add(0x20);
                else if (c == '=')
                {
                    if (i + 2 >= encoded.Length) throw new FormatException("Truncated Q escape.");
                    bytes.Add(Convert.ToByte(encoded.Substring(i + 1, 2), 16));
                    i += 2;
                }
                else if (c > 0x20 && c < 0x7F && c != '?') bytes.Add((byte)c);
                else throw new FormatException("Character not allowed in a Q encoded word.");
            }

            return bytes.ToArray();
        }

        #endregion
    }
}
