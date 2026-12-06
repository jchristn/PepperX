namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Splits a TAG value as RediSearch 8.12.1's tag index does (<c>tokenizeTagString</c> and
    /// <c>TagIndex_SepString</c>): on the field's separator, trimming white space around each value, skipping empty
    /// values (kept as <c>""</c> with <c>INDEXEMPTY</c>), lower-casing unless <c>CASESENSITIVE</c>, and cutting each
    /// value at <see cref="MaxTagLength"/> bytes. A separator of <c>'\0'</c> (JSON's default) keeps the value whole.
    /// </summary>
    public static class TagTokenizer
    {
        #region Public-Members

        /// <summary>
        /// <c>MAX_TAG_LEN</c>: the longest tag value kept (characters here; RediSearch counts bytes).
        /// </summary>
        public static int MaxTagLength { get; set; } = 0x1000;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Split one value.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="separator">Separator, or <c>'\0'</c> for none.</param>
        /// <param name="caseSensitive">Keep case.</param>
        /// <param name="indexEmpty">The field is <c>INDEXEMPTY</c>.</param>
        /// <returns>Tags in order (duplicates kept).</returns>
        public static List<string> Split(string value, char separator, bool caseSensitive, bool indexEmpty)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            List<string> result = new List<string>();
            int nul = value.IndexOf('\0');
            if (nul >= 0) value = value.Substring(0, nul);
            if (separator == '\0')
            {
                result.Add(caseSensitive ? value : SearchText.ToLower(value));
                return result;
            }

            bool lastIsSeparator = value.Length > 0 && value[value.Length - 1] == separator;
            int p = 0;
            bool anyRead = false;
            while (true)
            {
                int start = p;
                if (!indexEmpty)
                {
                    while (start < value.Length && (SearchText.IsSpace(value[start]) || value[start] == separator)) start++;
                }
                else
                {
                    bool foundSpace = start < value.Length && SearchText.IsSpace(value[start]);
                    while (start < value.Length && SearchText.IsSpace(value[start])) start++;
                    if (start < value.Length && value[start] == separator)
                    {
                        p = start + 1;
                        anyRead = true;
                        result.Add("");
                        continue;
                    }
                    if (start >= value.Length && foundSpace)
                    {
                        p = start;
                        anyRead = true;
                        result.Add("");
                        continue;
                    }
                }
                if (start >= value.Length)
                {
                    p = start;
                    break;
                }

                int end = start;
                int lastChar = start;
                for (; end < value.Length; end++)
                {
                    if (value[end] == separator)
                    {
                        end++;
                        break;
                    }
                    if (!SearchText.IsSpace(value[end])) lastChar = end;
                }
                string tag = value.Substring(start, lastChar - start + 1);
                p = end;
                anyRead = true;
                if (!caseSensitive) tag = SearchText.ToLower(tag);
                if (tag.Length > MaxTagLength) tag = tag.Substring(0, MaxTagLength);
                result.Add(tag);
            }

            if (indexEmpty && (!anyRead || lastIsSeparator)) result.Add("");
            return result;
        }

        #endregion
    }
}
