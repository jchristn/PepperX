namespace PepperX.Core.Database.Postgresql
{
    /// <summary>
    /// What a single-member write or delete found before it changed the row, so the caller can maintain the
    /// value's member counters exactly.
    /// </summary>
    public sealed class MemberChangeResult
    {
        #region Public-Members

        /// <summary>
        /// Whether a row for the member existed before the change (live or not).
        /// </summary>
        public bool Existed { get; }

        /// <summary>
        /// Whether the prior row was live (for hash fields: not past its expiry). False when no row existed.
        /// </summary>
        public bool WasLive { get; }

        /// <summary>
        /// Member bytes of the prior row (see <see cref="PostgresqlMemberBytes"/>); zero when no row existed.
        /// </summary>
        public long PreviousBytes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a result.
        /// </summary>
        /// <param name="existed">Whether a prior row existed.</param>
        /// <param name="wasLive">Whether the prior row was live.</param>
        /// <param name="previousBytes">Member bytes of the prior row.</param>
        public MemberChangeResult(bool existed, bool wasLive, long previousBytes)
        {
            Existed = existed;
            WasLive = existed && wasLive;
            PreviousBytes = existed ? previousBytes : 0;
        }

        #endregion
    }
}
