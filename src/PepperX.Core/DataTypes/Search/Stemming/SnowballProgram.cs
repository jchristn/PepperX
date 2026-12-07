// Ported from the Snowball C# runtime (Copyright (c) 2001 Dr Martin Porter, 2002 Richard Boulton, 2015 Cesar Souza,
// 2018 Olly Betts; BSD 3-clause licence, https://snowballstem.org/).

namespace PepperX.Core.DataTypes.Search.Stemming
{
    using System.Text;

    /// <summary>
    /// The Snowball runtime: the buffer, cursor, limits, and slice operations every generated stemmer uses. One
    /// instance stems one word at a time and is not thread-safe.
    /// </summary>
    internal abstract class SnowballProgram
    {
        #region Protected-Members

        /// <summary>
        /// The word being stemmed.
        /// </summary>
        protected StringBuilder Current = new StringBuilder();

        /// <summary>
        /// Cursor.
        /// </summary>
        protected int Cursor;

        /// <summary>
        /// Forward limit.
        /// </summary>
        protected int Limit;

        /// <summary>
        /// Backward limit.
        /// </summary>
        protected int LimitBackward;

        /// <summary>
        /// Slice start.
        /// </summary>
        protected int Bra;

        /// <summary>
        /// Slice end.
        /// </summary>
        protected int Ket;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stem one word.
        /// </summary>
        /// <param name="word">Word (already lower case, as RediSearch passes it).</param>
        /// <returns>Stem.</returns>
        public string Stem(string word)
        {
            Current.Clear();
            Current.Append(word);
            Cursor = 0;
            Limit = Current.Length;
            LimitBackward = 0;
            Bra = Cursor;
            Ket = Limit;
            Run();
            return Current.ToString();
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// The generated algorithm.
        /// </summary>
        /// <returns>Whether the top-level routine succeeded (ignored).</returns>
        protected abstract bool Run();

        /// <summary>
        /// Grouping test forward.
        /// </summary>
        /// <param name="s">Grouping characters.</param>
        /// <param name="min">Lowest character.</param>
        /// <param name="max">Highest character.</param>
        /// <param name="repeat">Repeat.</param>
        /// <returns>-1 at the limit, 1 on a miss, 0 on success.</returns>
        protected int InGrouping(string s, int min, int max, bool repeat)
        {
            do
            {
                if (Cursor >= Limit) return -1;
                char ch = Current[Cursor];
                if (ch > max || ch < min) return 1;
                if (s.IndexOf(ch) < 0) return 1;
                Cursor++;
            }
            while (repeat);
            return 0;
        }

        /// <summary>
        /// Grouping test backward.
        /// </summary>
        /// <param name="s">Grouping characters.</param>
        /// <param name="min">Lowest character.</param>
        /// <param name="max">Highest character.</param>
        /// <param name="repeat">Repeat.</param>
        /// <returns>-1 at the limit, 1 on a miss, 0 on success.</returns>
        protected int InGroupingB(string s, int min, int max, bool repeat)
        {
            do
            {
                if (Cursor <= LimitBackward) return -1;
                char ch = Current[Cursor - 1];
                if (ch > max || ch < min) return 1;
                if (s.IndexOf(ch) < 0) return 1;
                Cursor--;
            }
            while (repeat);
            return 0;
        }

        /// <summary>
        /// Negative grouping test forward.
        /// </summary>
        /// <param name="s">Grouping characters.</param>
        /// <param name="min">Lowest character.</param>
        /// <param name="max">Highest character.</param>
        /// <param name="repeat">Repeat.</param>
        /// <returns>-1 at the limit, 1 on a miss, 0 on success.</returns>
        protected int OutGrouping(string s, int min, int max, bool repeat)
        {
            do
            {
                if (Cursor >= Limit) return -1;
                char ch = Current[Cursor];
                if (ch > max || ch < min || s.IndexOf(ch) < 0)
                {
                    Cursor++;
                    continue;
                }
                return 1;
            }
            while (repeat);
            return 0;
        }

        /// <summary>
        /// Negative grouping test backward.
        /// </summary>
        /// <param name="s">Grouping characters.</param>
        /// <param name="min">Lowest character.</param>
        /// <param name="max">Highest character.</param>
        /// <param name="repeat">Repeat.</param>
        /// <returns>-1 at the limit, 1 on a miss, 0 on success.</returns>
        protected int OutGroupingB(string s, int min, int max, bool repeat)
        {
            do
            {
                if (Cursor <= LimitBackward) return -1;
                char ch = Current[Cursor - 1];
                if (ch > max || ch < min || s.IndexOf(ch) < 0)
                {
                    Cursor--;
                    continue;
                }
                return 1;
            }
            while (repeat);
            return 0;
        }

        /// <summary>
        /// Match a literal forward.
        /// </summary>
        /// <param name="s">Literal.</param>
        /// <returns>Matched.</returns>
        protected bool EqS(string s)
        {
            if (Limit - Cursor < s.Length) return false;
            for (int i = 0; i != s.Length; i++)
            {
                if (Current[Cursor + i] != s[i]) return false;
            }
            Cursor += s.Length;
            return true;
        }

        /// <summary>
        /// Match a string variable forward.
        /// </summary>
        /// <param name="s">Variable.</param>
        /// <returns>Matched.</returns>
        protected bool EqS(StringBuilder s)
        {
            return EqS(s.ToString());
        }

        /// <summary>
        /// Match a literal backward.
        /// </summary>
        /// <param name="s">Literal.</param>
        /// <returns>Matched.</returns>
        protected bool EqSB(string s)
        {
            if (Cursor - LimitBackward < s.Length) return false;
            for (int i = 0; i != s.Length; i++)
            {
                if (Current[Cursor - s.Length + i] != s[i]) return false;
            }
            Cursor -= s.Length;
            return true;
        }

        /// <summary>
        /// Match a string variable backward.
        /// </summary>
        /// <param name="s">Variable.</param>
        /// <returns>Matched.</returns>
        protected bool EqSB(StringBuilder s)
        {
            return EqSB(s.ToString());
        }

        /// <summary>
        /// Find the longest matching entry forward.
        /// </summary>
        /// <param name="v">Table.</param>
        /// <returns>The entry's result, or 0.</returns>
        protected int FindAmong(Among[] v)
        {
            int i = 0;
            int j = v.Length;
            int c = Cursor;
            int l = Limit;
            int commonI = 0;
            int commonJ = 0;
            bool firstKeyInspected = false;
            while (true)
            {
                int k = i + ((j - i) >> 1);
                int diff = 0;
                int common = commonI < commonJ ? commonI : commonJ;
                Among w = v[k];
                for (int i2 = common; i2 < w.SearchString.Length; i2++)
                {
                    if (c + common == l)
                    {
                        diff = -1;
                        break;
                    }
                    diff = Current[c + common] - w.SearchString[i2];
                    if (diff != 0) break;
                    common++;
                }
                if (diff < 0)
                {
                    j = k;
                    commonJ = common;
                }
                else
                {
                    i = k;
                    commonI = common;
                }
                if (j - i <= 1)
                {
                    if (i > 0) break;
                    if (j == i) break;
                    if (firstKeyInspected) break;
                    firstKeyInspected = true;
                }
            }
            while (true)
            {
                Among w = v[i];
                if (commonI >= w.SearchString.Length)
                {
                    Cursor = c + w.SearchString.Length;
                    if (w.Action == null) return w.Result;
                    bool res = w.Action();
                    Cursor = c + w.SearchString.Length;
                    if (res) return w.Result;
                }
                i = w.MatchIndex;
                if (i < 0) return 0;
            }
        }

        /// <summary>
        /// Find the longest matching entry backward.
        /// </summary>
        /// <param name="v">Table.</param>
        /// <returns>The entry's result, or 0.</returns>
        protected int FindAmongB(Among[] v)
        {
            int i = 0;
            int j = v.Length;
            int c = Cursor;
            int lb = LimitBackward;
            int commonI = 0;
            int commonJ = 0;
            bool firstKeyInspected = false;
            while (true)
            {
                int k = i + ((j - i) >> 1);
                int diff = 0;
                int common = commonI < commonJ ? commonI : commonJ;
                Among w = v[k];
                for (int i2 = w.SearchString.Length - 1 - common; i2 >= 0; i2--)
                {
                    if (c - common == lb)
                    {
                        diff = -1;
                        break;
                    }
                    diff = Current[c - 1 - common] - w.SearchString[i2];
                    if (diff != 0) break;
                    common++;
                }
                if (diff < 0)
                {
                    j = k;
                    commonJ = common;
                }
                else
                {
                    i = k;
                    commonI = common;
                }
                if (j - i <= 1)
                {
                    if (i > 0) break;
                    if (j == i) break;
                    if (firstKeyInspected) break;
                    firstKeyInspected = true;
                }
            }
            while (true)
            {
                Among w = v[i];
                if (commonI >= w.SearchString.Length)
                {
                    Cursor = c - w.SearchString.Length;
                    if (w.Action == null) return w.Result;
                    bool res = w.Action();
                    Cursor = c - w.SearchString.Length;
                    if (res) return w.Result;
                }
                i = w.MatchIndex;
                if (i < 0) return 0;
            }
        }

        /// <summary>
        /// Replace the characters between two positions.
        /// </summary>
        /// <param name="cBra">Start.</param>
        /// <param name="cKet">End.</param>
        /// <param name="s">Replacement.</param>
        /// <returns>Length adjustment.</returns>
        protected int ReplaceS(int cBra, int cKet, string s)
        {
            int adjustment = s.Length - (cKet - cBra);
            Current.Remove(cBra, cKet - cBra);
            Current.Insert(cBra, s);
            Limit += adjustment;
            if (Cursor >= cKet) Cursor += adjustment;
            else if (Cursor > cBra) Cursor = cBra;
            return adjustment;
        }

        /// <summary>
        /// Replace the slice.
        /// </summary>
        /// <param name="s">Replacement.</param>
        protected void SliceFrom(string s)
        {
            ReplaceS(Bra, Ket, s);
        }

        /// <summary>
        /// Replace the slice with a string variable.
        /// </summary>
        /// <param name="s">Replacement.</param>
        protected void SliceFrom(StringBuilder s)
        {
            ReplaceS(Bra, Ket, s.ToString());
        }

        /// <summary>
        /// Delete the slice.
        /// </summary>
        protected void SliceDel()
        {
            ReplaceS(Bra, Ket, "");
        }

        /// <summary>
        /// Insert at a position, adjusting the slice.
        /// </summary>
        /// <param name="cBra">Start.</param>
        /// <param name="cKet">End.</param>
        /// <param name="s">Text.</param>
        protected void Insert(int cBra, int cKet, string s)
        {
            int adjustment = ReplaceS(cBra, cKet, s);
            if (cBra <= Bra) Bra += adjustment;
            if (cBra <= Ket) Ket += adjustment;
        }

        /// <summary>
        /// Insert a string variable at a position, adjusting the slice.
        /// </summary>
        /// <param name="cBra">Start.</param>
        /// <param name="cKet">End.</param>
        /// <param name="s">Text.</param>
        protected void Insert(int cBra, int cKet, StringBuilder s)
        {
            Insert(cBra, cKet, s.ToString());
        }

        /// <summary>
        /// Copy the slice into a string variable.
        /// </summary>
        /// <param name="s">Variable.</param>
        protected void SliceTo(StringBuilder s)
        {
            s.Clear();
            s.Append(Current.ToString(Bra, Ket - Bra));
        }

        /// <summary>
        /// Copy the buffer up to the limit into a string variable.
        /// </summary>
        /// <param name="s">Variable.</param>
        protected void AssignTo(StringBuilder s)
        {
            s.Clear();
            s.Append(Current.ToString(0, Limit));
        }

        #endregion
    }
}
