namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// Redis glob matching (<c>stringmatchlen</c>) for KEYS, SCAN MATCH, PSUBSCRIBE, and the rest:
    /// <c>*</c>, <c>?</c>, <c>[...]</c> with <c>^</c> and ranges, and backslash escapes, over bytes. Bytes
    /// compare unsigned, as on the arm64 and x86-64 builds of Redis for ASCII patterns.
    /// </summary>
    public static class GlobPattern
    {
        #region Public-Methods

        /// <summary>
        /// Whether a string matches a pattern.
        /// </summary>
        /// <param name="pattern">Pattern bytes.</param>
        /// <param name="value">Value bytes.</param>
        /// <param name="noCase">Case-insensitive matching.</param>
        /// <returns>True on a match.</returns>
        public static bool IsMatch(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> value, bool noCase = false)
        {
            bool skipLongerMatches = false;
            return Match(pattern, value, noCase, ref skipLongerMatches, 0);
        }

        #endregion

        #region Private-Methods

        private static bool Match(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> str, bool noCase, ref bool skipLongerMatches, int nesting)
        {
            if (nesting > 1000) return false;

            int p = 0;
            int s = 0;
            int patternLen = pattern.Length;
            int stringLen = str.Length;

            while (patternLen > 0 && stringLen > 0)
            {
                switch (pattern[p])
                {
                    case (byte)'*':
                        while (patternLen > 0 && At(pattern, p + 1) == '*')
                        {
                            p++;
                            patternLen--;
                        }
                        if (patternLen == 1) return true;
                        while (stringLen > 0)
                        {
                            if (Match(pattern.Slice(p + 1, patternLen - 1), str.Slice(s, stringLen), noCase, ref skipLongerMatches, nesting + 1)) return true;
                            if (skipLongerMatches) return false;
                            s++;
                            stringLen--;
                        }
                        skipLongerMatches = true;
                        return false;

                    case (byte)'?':
                        s++;
                        stringLen--;
                        break;

                    case (byte)'[':
                    {
                        p++;
                        patternLen--;
                        bool not = At(pattern, p) == '^';
                        if (not)
                        {
                            p++;
                            patternLen--;
                        }
                        bool match = false;
                        while (true)
                        {
                            if (At(pattern, p) == '\\' && patternLen >= 2)
                            {
                                p++;
                                patternLen--;
                                if (At(pattern, p) == str[s]) match = true;
                            }
                            else if (At(pattern, p) == ']')
                            {
                                break;
                            }
                            else if (patternLen == 0)
                            {
                                p--;
                                patternLen++;
                                break;
                            }
                            else if (patternLen >= 3 && At(pattern, p + 1) == '-')
                            {
                                int start = At(pattern, p);
                                int end = At(pattern, p + 2);
                                int c = str[s];
                                if (start > end)
                                {
                                    int t = start;
                                    start = end;
                                    end = t;
                                }
                                if (noCase)
                                {
                                    start = Lower(start);
                                    end = Lower(end);
                                    c = Lower(c);
                                }
                                p += 2;
                                patternLen -= 2;
                                if (c >= start && c <= end) match = true;
                            }
                            else
                            {
                                if (!noCase)
                                {
                                    if (At(pattern, p) == str[s]) match = true;
                                }
                                else
                                {
                                    if (Lower(At(pattern, p)) == Lower(str[s])) match = true;
                                }
                            }
                            p++;
                            patternLen--;
                        }
                        if (not) match = !match;
                        if (!match) return false;
                        s++;
                        stringLen--;
                        break;
                    }

                    case (byte)'\\':
                        if (patternLen >= 2)
                        {
                            p++;
                            patternLen--;
                        }
                        if (!CharEquals(At(pattern, p), str[s], noCase)) return false;
                        s++;
                        stringLen--;
                        break;

                    default:
                        if (!CharEquals(pattern[p], str[s], noCase)) return false;
                        s++;
                        stringLen--;
                        break;
                }

                p++;
                patternLen--;
                if (stringLen == 0)
                {
                    while (patternLen > 0 && At(pattern, p) == '*')
                    {
                        p++;
                        patternLen--;
                    }
                    break;
                }
            }

            return patternLen == 0 && stringLen == 0;
        }

        private static int At(ReadOnlySpan<byte> s, int i)
        {
            return i >= 0 && i < s.Length ? s[i] : 0;
        }

        private static int Lower(int c)
        {
            return c >= 'A' && c <= 'Z' ? c + 32 : c;
        }

        private static bool CharEquals(int a, int b, bool noCase)
        {
            return noCase ? Lower(a) == Lower(b) : a == b;
        }

        #endregion
    }
}
