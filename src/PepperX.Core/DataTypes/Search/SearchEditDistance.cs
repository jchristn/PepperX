namespace PepperX.Core.DataTypes.Search
{
    using System;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The edit distance of fuzzy terms and of spelling suggestions.
    /// </summary>
    internal static class SearchEditDistance
    {
        #region Private-Members

        // Words that are shorter are compared without an allocation.
        private const int _StackLength = 256;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a word becomes another with few insertions, deletions, and replacements of one character.
        /// </summary>
        /// <param name="a">Word.</param>
        /// <param name="b">Other word.</param>
        /// <param name="most">Most changes.</param>
        /// <returns>True when so many are enough.</returns>
        internal static bool IsWithin(string a, string b, int most)
        {
            if (Math.Abs(a.Length - b.Length) > most) return false;
            // Row i holds the distances of the first i characters of a. Only the places next to the diagonal can be small enough.
            Span<int> previous = b.Length < _StackLength ? stackalloc int[b.Length + 1] : new int[b.Length + 1];
            Span<int> current = b.Length < _StackLength ? stackalloc int[b.Length + 1] : new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) previous[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                CommandBudget.Work(2 * most);
                int first = Math.Max(1, i - most);
                int last = Math.Min(b.Length, i + most);
                current[first - 1] = first == 1 ? i : most + 1;
                int least = current[first - 1];
                for (int j = first; j <= last; j++)
                {
                    int above = j == i + most ? most + 1 : previous[j] + 1;
                    int value = Math.Min(Math.Min(above, current[j - 1] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                    current[j] = value;
                    if (value < least) least = value;
                }
                if (least > most) return false;
                Span<int> other = previous;
                previous = current;
                current = other;
            }
            return previous[b.Length] <= most;
        }

        #endregion
    }
}
