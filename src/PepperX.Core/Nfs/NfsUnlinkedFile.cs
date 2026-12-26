namespace PepperX.Core.Nfs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// A file this controller's NFSv4 clients hold open whose last name they, or others through this controller, removed.
    /// </summary>
    internal sealed class NfsUnlinkedFile
    {
        #region Internal-Members

        internal NfsObjectRecord Record { get; }

        internal FsOpenHandle Handle { get; }

        #endregion

        #region Constructors-and-Factories

        internal NfsUnlinkedFile(NfsObjectRecord record, FsOpenHandle handle)
        {
            Record = record ?? throw new ArgumentNullException(nameof(record));
            Handle = handle ?? throw new ArgumentNullException(nameof(handle));
        }

        #endregion
    }
}
