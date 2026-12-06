namespace PepperX.Core.Database.Postgresql
{
    /// <summary>
    /// A number of members and their member bytes, as inserted or removed by a bulk operation.
    /// </summary>
    public sealed class MemberCountResult
    {
        #region Public-Members

        /// <summary>
        /// Number of members.
        /// </summary>
        public long Count { get; }

        /// <summary>
        /// Member bytes (see <see cref="PostgresqlMemberBytes"/>).
        /// </summary>
        public long Bytes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a result.
        /// </summary>
        /// <param name="count">Number of members.</param>
        /// <param name="bytes">Member bytes.</param>
        public MemberCountResult(long count, long bytes)
        {
            Count = count;
            Bytes = bytes;
        }

        #endregion
    }
}
