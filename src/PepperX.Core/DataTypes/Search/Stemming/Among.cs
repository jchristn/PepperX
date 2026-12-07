// Ported from the Snowball C# runtime (Copyright (c) 2001 Dr Martin Porter, 2002 Richard Boulton, 2015 Cesar Souza,
// 2018 Olly Betts; BSD 3-clause licence, https://snowballstem.org/).

namespace PepperX.Core.DataTypes.Search.Stemming
{
    using System;

    /// <summary>
    /// One entry of a Snowball <c>among</c> table: a search string, the index of the longest entry it extends, the
    /// result code, and an optional routine that must also succeed.
    /// </summary>
    internal sealed class Among
    {
        #region Public-Members

        /// <summary>
        /// The string to match.
        /// </summary>
        public string SearchString { get; }

        /// <summary>
        /// Index of the longest entry that is a prefix (forward) or suffix (backward) of this one, or -1.
        /// </summary>
        public int MatchIndex { get; }

        /// <summary>
        /// Result returned when this entry matches.
        /// </summary>
        public int Result { get; }

        /// <summary>
        /// Routine that must succeed for the entry to match, or null.
        /// </summary>
        public Func<bool>? Action { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="searchString">Search string.</param>
        /// <param name="matchIndex">Match index.</param>
        /// <param name="result">Result.</param>
        public Among(string searchString, int matchIndex, int result)
            : this(searchString, matchIndex, result, null)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="searchString">Search string.</param>
        /// <param name="matchIndex">Match index.</param>
        /// <param name="result">Result.</param>
        /// <param name="action">Routine, or null.</param>
        public Among(string searchString, int matchIndex, int result, Func<bool>? action)
        {
            SearchString = searchString;
            MatchIndex = matchIndex;
            Result = result;
            Action = action;
        }

        #endregion
    }
}
