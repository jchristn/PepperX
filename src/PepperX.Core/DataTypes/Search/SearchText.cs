namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Text;

    /// <summary>
    /// RediSearch's string helpers: Unicode lower-casing (<c>unicode_tolower</c>), unescaping
    /// (<c>rm_strndup_unescape</c>), and normalizing (<c>rm_normalize</c>: unescape then lower-case). Escapes are a
    /// backslash before an ASCII punctuation or white-space character, as C's <c>ispunct</c>/<c>isspace</c> see them.
    /// </summary>
    public static class SearchText
    {
        #region Public-Methods

        /// <summary>
        /// C <c>ispunct</c> in the C locale.
        /// </summary>
        /// <param name="c">Character.</param>
        /// <returns>True for ASCII punctuation.</returns>
        public static bool IsPunct(int c)
        {
            return (c >= 0x21 && c <= 0x2F) || (c >= 0x3A && c <= 0x40) || (c >= 0x5B && c <= 0x60) || (c >= 0x7B && c <= 0x7E);
        }

        /// <summary>
        /// C <c>isspace</c> in the C locale.
        /// </summary>
        /// <param name="c">Character.</param>
        /// <returns>True for space, tab, newline, vertical tab, form feed, and carriage return.</returns>
        public static bool IsSpace(int c)
        {
            return c == ' ' || (c >= 0x09 && c <= 0x0D);
        }

        /// <summary>
        /// C <c>iscntrl</c> in the C locale.
        /// </summary>
        /// <param name="c">Character.</param>
        /// <returns>True for ASCII control characters.</returns>
        public static bool IsControl(int c)
        {
            return (c >= 0 && c < 0x20) || c == 0x7F;
        }

        /// <summary>
        /// Lower-case as RediSearch does: ASCII A-Z for pure ASCII text, otherwise Unicode lower-case mapping. The
        /// text is cut at an embedded NUL, as <c>unicode_tolower</c> does.
        /// </summary>
        /// <param name="s">Text.</param>
        /// <returns>Lower-case text.</returns>
        public static string ToLower(string s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            int nul = s.IndexOf('\0');
            if (nul >= 0) s = s.Substring(0, nul);
            bool ascii = true;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] >= 0x80)
                {
                    ascii = false;
                    break;
                }
            }
            if (ascii)
            {
                StringBuilder? sb = null;
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c >= 'A' && c <= 'Z')
                    {
                        if (sb == null) sb = new StringBuilder(s, 0, i, s.Length);
                        sb.Append((char)(c + 32));
                    }
                    else if (sb != null)
                    {
                        sb.Append(c);
                    }
                }
                return sb == null ? s : sb.ToString();
            }
            return s.ToLowerInvariant();
        }

        /// <summary>
        /// Remove backslashes that escape punctuation or white space (<c>rm_strndup_unescape</c>).
        /// </summary>
        /// <param name="s">Text.</param>
        /// <returns>Unescaped text.</returns>
        public static string Unescape(string s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            if (s.IndexOf('\\') < 0) return s;
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length && (IsPunct(s[i + 1]) || IsSpace(s[i + 1]))) continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Unescape then lower-case (<c>rm_normalize</c>).
        /// </summary>
        /// <param name="s">Text.</param>
        /// <returns>Normalized text.</returns>
        public static string Normalize(string s)
        {
            return ToLower(Unescape(s));
        }

        #endregion
    }
}
