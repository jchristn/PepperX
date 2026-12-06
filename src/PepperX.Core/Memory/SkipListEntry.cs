namespace PepperX.Core.Memory
{
    /// <summary>
    /// One element of a <see cref="SkipList"/>: a member and its score.
    /// </summary>
    public readonly struct SkipListEntry
    {
        #region Public-Members

        /// <summary>
        /// The score.
        /// </summary>
        public double Score
        {
            get
            {
                return _Score;
            }
        }

        /// <summary>
        /// The member.
        /// </summary>
        public ByteKey Member
        {
            get
            {
                return _Member;
            }
        }

        #endregion

        #region Private-Members

        private readonly double _Score;
        private readonly ByteKey _Member;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an entry.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <param name="member">Member.</param>
        public SkipListEntry(double score, ByteKey member)
        {
            _Score = score;
            _Member = member;
        }

        #endregion
    }
}
