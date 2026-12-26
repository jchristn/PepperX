namespace PepperX.Core.Smb
{
    using System;

    /// <summary>
    /// One commit of a file's SMB writes, from <see cref="SmbOpenFile.BeginCommit"/>.
    /// </summary>
    internal sealed class SmbWriteCommit
    {
        #region Internal-Members

        /// <summary>
        /// Writes noted when the commit began.
        /// </summary>
        internal long Writes { get; }

        /// <summary>
        /// LastWriteTime after the commit, or null when no write moved it.
        /// </summary>
        internal DateTime? ModifiedUtc { get; }

        /// <summary>
        /// Whether the time must be set even when the bytes were committed in the background already.
        /// </summary>
        internal bool MustSetTime { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="writes">Writes noted when the commit began.</param>
        /// <param name="modifiedUtc">LastWriteTime after the commit, or null.</param>
        /// <param name="mustSetTime">Whether the time must be set even without bytes to commit.</param>
        internal SmbWriteCommit(long writes, DateTime? modifiedUtc, bool mustSetTime)
        {
            Writes = writes;
            ModifiedUtc = modifiedUtc;
            MustSetTime = mustSetTime;
        }

        #endregion
    }
}
