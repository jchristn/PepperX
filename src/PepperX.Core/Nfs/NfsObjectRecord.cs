namespace PepperX.Core.Nfs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// An object as the NFS frontend reads it: its entry (path, name, kind, object ID, listing cookie) and its current row,
    /// which is null for the root folder and for a folder that exists only because names are under it.
    /// </summary>
    internal sealed class NfsObjectRecord
    {
        #region Internal-Members

        /// <summary>
        /// The entry.
        /// </summary>
        internal FsEntry Entry { get; }

        /// <summary>
        /// The current row, or null.
        /// </summary>
        internal Extent? Row { get; }

        /// <summary>
        /// Where a folder listing resumes after this entry: the entry ID in Durable mode, the name in Memory mode.
        /// </summary>
        internal string Cursor { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="row">Row, or null.</param>
        /// <param name="cursor">Listing cursor.</param>
        internal NfsObjectRecord(FsEntry entry, Extent? row, string cursor)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            Row = row;
            Cursor = cursor ?? String.Empty;
        }

        #endregion
    }
}
