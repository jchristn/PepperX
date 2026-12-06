namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Text;

    /// <summary>
    /// A lexer token (<c>QueryToken</c>). As in RediSearch the lexer keeps one token and updates only some members
    /// per pattern, so a token can carry a stale text or type from an earlier one (visible in some error messages);
    /// the parser receives copies.
    /// </summary>
    internal sealed class QueryToken
    {
        #region Internal-Members

        /// <summary>
        /// The bytes <see cref="S"/> indexes (the query, or another buffer for unescaped names).
        /// </summary>
        internal byte[] Buffer = Array.Empty<byte>();

        /// <summary>
        /// Start of the text in <see cref="Buffer"/>.
        /// </summary>
        internal int S = 0;

        /// <summary>
        /// Length of the text in bytes.
        /// </summary>
        internal int Len = 0;

        /// <summary>
        /// Byte offset in the query, for errors.
        /// </summary>
        internal int Pos = 0;

        /// <summary>
        /// Numeric value.
        /// </summary>
        internal double NumVal = 0;

        /// <summary>
        /// Sign of a parameter reference (-1 for <c>-$p</c>).
        /// </summary>
        internal int Sign = 1;

        /// <summary>
        /// Value kind.
        /// </summary>
        internal QueryTokenTypeEnum Type = QueryTokenTypeEnum.Term;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A copy (the C token is passed by value).
        /// </summary>
        /// <returns>Copy.</returns>
        internal QueryToken Copy()
        {
            QueryToken t = new QueryToken();
            t.Buffer = Buffer;
            t.S = S;
            t.Len = Len;
            t.Pos = Pos;
            t.NumVal = NumVal;
            t.Sign = Sign;
            t.Type = Type;
            return t;
        }

        /// <summary>
        /// The text, decoded as UTF-8 (C's <c>%.*s</c>, which stops at a NUL byte).
        /// </summary>
        /// <returns>Text.</returns>
        internal string Text()
        {
            int len = Len;
            if (S < 0 || S > Buffer.Length) return String.Empty;
            if (len < 0 || S + len > Buffer.Length) len = Buffer.Length - S;
            if (len <= 0) return String.Empty;
            int nul = Array.IndexOf(Buffer, (byte)0, S, len);
            if (nul >= 0) len = nul - S;
            return Encoding.UTF8.GetString(Buffer, S, len);
        }

        /// <summary>
        /// The byte at an offset from <see cref="S"/>, or 0 past the end (C strings end in NUL).
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>Byte.</returns>
        internal int At(int offset)
        {
            int i = S + offset;
            return i >= 0 && i < Buffer.Length ? Buffer[i] : 0;
        }

        #endregion
    }
}
