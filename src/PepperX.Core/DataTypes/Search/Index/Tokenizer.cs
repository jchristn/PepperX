namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// RediSearch 8.12.1's simple tokenizer for TEXT fields (<c>tokenize.c</c> and <c>toksep.h</c>): splits on the
    /// separator set unless the separator is escaped with a backslash, removes unescaped blanks, control
    /// characters, and escaping backslashes (<c>DefaultNormalize</c>), lower-cases, drops stop words, and attaches
    /// the <c>+stem</c> (words of at least <see cref="MinStemLength"/> bytes) and the <c>&lt;phonetic</c> code
    /// (<see cref="MinPhoneticLength"/> bytes or more, PHONETIC fields). Positions continue across calls through
    /// <see cref="LastPosition"/>, as they continue across the fields of one document.
    /// </summary>
    public sealed class Tokenizer
    {
        #region Public-Members

        /// <summary>
        /// The separator characters (<c>ToksepMap_g</c>).
        /// </summary>
        public static string Separators { get; } = " \t,./(){}[]:;~!@#$%^&*-=+|'`\"<>?";

        /// <summary>
        /// <c>MINSTEMLEN</c> (default 4): shorter words are not stemmed when indexed.
        /// </summary>
        public int MinStemLength { get; set; } = 4;

        /// <summary>
        /// <c>minPhoneticTermLen</c> (default 3).
        /// </summary>
        public int MinPhoneticLength { get; set; } = 3;

        /// <summary>
        /// Stemming language.
        /// </summary>
        public SearchLanguageEnum Language { get; set; } = SearchLanguageEnum.English;

        /// <summary>
        /// Stop words (default list when not set).
        /// </summary>
        public StopWords StopWords { get; set; } = StopWords.Default;

        /// <summary>
        /// The last position handed out (0 before the first token).
        /// </summary>
        public int LastPosition { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a character is a token separator.
        /// </summary>
        /// <param name="c">Character.</param>
        /// <returns>True for a separator.</returns>
        public static bool IsSeparator(char c)
        {
            return c < 128 && Separators.IndexOf(c) >= 0;
        }

        /// <summary>
        /// Tokenize one text value.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="noStem">Field is <c>NOSTEM</c>.</param>
        /// <param name="phonetic">Field is <c>PHONETIC</c>.</param>
        /// <returns>Tokens in order.</returns>
        public List<SearchToken> Tokenize(string text, bool noStem, bool phonetic)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            List<SearchToken> tokens = new List<SearchToken>();
            bool emptyInput = text.Length == 0;
            int pos = 0;
            bool done = false;
            while (!done)
            {
                int start = pos;
                bool escaped = false;
                int end = -1;
                for (; pos < text.Length; pos++)
                {
                    char c = text[pos];
                    if (c == '\0') break;
                    if (IsSeparator(c) && !escaped)
                    {
                        end = pos;
                        pos++;
                        break;
                    }
                    escaped = !escaped && c == '\\';
                }
                string raw;
                if (end >= 0)
                {
                    raw = text.Substring(start, end - start);
                    if (pos >= text.Length || text[pos] == '\0') done = true;
                }
                else
                {
                    raw = text.Substring(start, pos - start);
                    done = true;
                }

                string normalized = Normalize(raw);
                if (normalized.Length == 0 && !emptyInput) continue;
                if (!emptyInput && StopWords.Contains(normalized)) continue;

                SearchToken token = new SearchToken();
                token.Term = normalized;
                token.Raw = raw;
                token.Position = ++LastPosition;
                int byteLength = Encoding.UTF8.GetByteCount(normalized);
                if (!noStem && byteLength >= MinStemLength)
                {
                    string? stem = SnowballStemmer.Stem(Language, normalized);
                    if (stem != null) token.Stem = SnowballStemmer.StemPrefix + stem;
                }
                if (phonetic && byteLength >= MinPhoneticLength)
                {
                    token.Phonetic = DoubleMetaphone.PrimaryTerm(normalized);
                }
                tokens.Add(token);
            }
            return tokens;
        }

        /// <summary>
        /// <c>DefaultNormalize</c>: remove unescaped blanks, control characters, and escaping backslashes, then
        /// lower-case.
        /// </summary>
        /// <param name="raw">Raw token.</param>
        /// <returns>Normalized token.</returns>
        public static string Normalize(string raw)
        {
            if (raw == null) throw new ArgumentNullException(nameof(raw));
            StringBuilder sb = new StringBuilder(raw.Length);
            bool escaped = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                bool blank = c == ' ' || c == '\t';
                if ((blank && !escaped) || SearchText.IsControl(c))
                {
                }
                else if (c == '\\' && !escaped)
                {
                    escaped = true;
                    continue;
                }
                else
                {
                    sb.Append(c);
                }
                escaped = false;
            }
            return SearchText.ToLower(sb.ToString());
        }

        #endregion
    }
}
