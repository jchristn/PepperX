namespace PepperX.Core.Nfs
{
    using System;

    /// <summary>
    /// An object an NFS request names, resolved: the export it was reached through, its record, and who the caller acts as.
    /// </summary>
    internal sealed class NfsTarget
    {
        #region Internal-Members

        /// <summary>
        /// The export.
        /// </summary>
        internal NfsServedExport Served { get; }

        /// <summary>
        /// The object.
        /// </summary>
        internal NfsObjectRecord Record { get; }

        /// <summary>
        /// The caller's identity in the export.
        /// </summary>
        internal NfsCallerIdentity Who { get; }

        /// <summary>
        /// The object's ID (the export folder's ID for the container root).
        /// </summary>
        internal long ObjectId
        {
            get
            {
                return Record.Entry.ObjectId > 0 ? Record.Entry.ObjectId : Served.Container.RootObjectId;
            }
        }

        /// <summary>
        /// The source identifier of the object in its export.
        /// </summary>
        internal string SourceId
        {
            get
            {
                return NfsSourceId.ForObject(Served.Export.Id, ObjectId);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="served">Export.</param>
        /// <param name="record">Object.</param>
        /// <param name="who">Identity.</param>
        internal NfsTarget(NfsServedExport served, NfsObjectRecord record, NfsCallerIdentity who)
        {
            Served = served ?? throw new ArgumentNullException(nameof(served));
            Record = record ?? throw new ArgumentNullException(nameof(record));
            Who = who ?? throw new ArgumentNullException(nameof(who));
        }

        #endregion
    }
}
