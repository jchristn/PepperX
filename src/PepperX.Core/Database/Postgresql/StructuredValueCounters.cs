namespace PepperX.Core.Database.Postgresql
{
    /// <summary>
    /// A structured value's counters after a change was recorded on its extents row.
    /// </summary>
    public sealed class StructuredValueCounters
    {
        #region Public-Members

        /// <summary>
        /// The new version (change counter).
        /// </summary>
        public long Version { get; }

        /// <summary>
        /// Number of members after the change.
        /// </summary>
        public long MemberCount { get; }

        /// <summary>
        /// Member bytes after the change.
        /// </summary>
        public long MemberBytes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate counters.
        /// </summary>
        /// <param name="version">Version.</param>
        /// <param name="memberCount">Member count.</param>
        /// <param name="memberBytes">Member bytes.</param>
        public StructuredValueCounters(long version, long memberCount, long memberBytes)
        {
            Version = version;
            MemberCount = memberCount;
            MemberBytes = memberBytes;
        }

        #endregion
    }
}
