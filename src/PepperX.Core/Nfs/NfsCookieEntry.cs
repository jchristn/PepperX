namespace PepperX.Core.Nfs
{
    /// <summary>
    /// Where a folder listing resumes for an NFS READDIR cookie, in Memory mode, whose listing cursor is a name rather than
    /// a number.
    /// </summary>
    internal sealed class NfsCookieEntry
    {
        #region Internal-Members

        /// <summary>
        /// The folder's source identifier.
        /// </summary>
        internal string DirectoryId { get; }

        /// <summary>
        /// The listing cursor the cookie stands for.
        /// </summary>
        internal string Cursor { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="directoryId">Folder.</param>
        /// <param name="cursor">Cursor.</param>
        internal NfsCookieEntry(string directoryId, string cursor)
        {
            DirectoryId = directoryId;
            Cursor = cursor;
        }

        #endregion
    }
}
