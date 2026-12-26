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

        /// <summary>
        /// The container root folder's attributes that differ from the container's defaults (FP3.12), for the root's record;
        /// null otherwise.
        /// </summary>
        internal FsRootAttributes? RootAttributes { get; }

        /// <summary>
        /// True for a file whose last name is gone and which a client still holds open.
        /// </summary>
        internal bool Unlinked { get; private init; } = false;

        /// <summary>
        /// The commit mark of the data path from before the row was read: a commit of the file since then makes the row's size and
        /// times old.
        /// </summary>
        internal long Mark { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="row">Row, or null.</param>
        /// <param name="cursor">Listing cursor.</param>
        /// <param name="rootAttributes">The root folder's attributes, for the container root's record; null otherwise.</param>
        /// <param name="mark">Commit mark from before the row was read.</param>
        internal NfsObjectRecord(FsEntry entry, Extent? row, string cursor, FsRootAttributes? rootAttributes, long mark)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            Row = row;
            Cursor = cursor ?? String.Empty;
            RootAttributes = rootAttributes;
            Mark = mark;
        }

        #endregion

        #region Internal-Methods

        internal NfsObjectRecord AsUnlinked()
        {
            return new NfsObjectRecord(Entry, Row, Cursor, RootAttributes, Mark) { Unlinked = true };
        }

        #endregion
    }
}
