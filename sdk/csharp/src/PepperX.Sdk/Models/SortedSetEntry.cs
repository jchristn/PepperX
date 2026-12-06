namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A sorted set member and its score.
    /// </summary>
    public class SortedSetEntry
    {
        #region Public-Members

        /// <summary>The member.</summary>
        public string Member { get; set; } = String.Empty;

        /// <summary>The score. Infinities travel as the strings <c>inf</c> and <c>-inf</c>.</summary>
        public double Score { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty entry.
        /// </summary>
        public SortedSetEntry()
        {
        }

        /// <summary>
        /// Instantiate an entry.
        /// </summary>
        /// <param name="member">The member.</param>
        /// <param name="score">The score.</param>
        public SortedSetEntry(string member, double score)
        {
            Member = member ?? String.Empty;
            Score = score;
        }

        #endregion
    }
}
