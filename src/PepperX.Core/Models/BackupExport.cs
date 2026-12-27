namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using PepperX.Core.Storage;

    /// <summary>
    /// A backup's metadata export (D37), written through the storage driver next to the extent files. It holds
    /// everything a restore needs beyond the files themselves, so a backup can be restored even into a database
    /// that has never seen it (<c>rehydrate --from-backup</c>).
    /// </summary>
    public class BackupExport
    {
        #region Public-Members

        /// <summary>
        /// The format version this release writes. Version 2 (0.7.0) adds the bytes of inline versions and the piece lists
        /// of piece-list versions to their records; version 3 (0.7.0, archive/FILE_PROTOCOLS_PLAN.md FP4.6) adds the other names of
        /// hard-linked files, and a restore gives each object the object ID its record holds when that ID is free. Exports of
        /// versions 1 and 2 still restore unchanged.
        /// </summary>
        public const int CurrentFormatVersion = 3;

        /// <summary>
        /// Export format version: 1, 2, or 3 (an export without the field reads as 1). A version 1 export has no content for
        /// inline or piece-list versions, which then restore only into the database that took the backup.
        /// </summary>
        public int FormatVersion { get; set; } = 1;

        /// <summary>
        /// The backup record as it was when the export was written.
        /// </summary>
        public Backup Backup
        {
            get
            {
                return _Backup;
            }
            set
            {
                _Backup = value ?? new Backup();
            }
        }

        /// <summary>
        /// The backed-up containers and their settings.
        /// </summary>
        public List<ContainerManifest> Containers
        {
            get
            {
                return _Containers;
            }
            set
            {
                _Containers = value ?? new List<ContainerManifest>();
            }
        }

        /// <summary>
        /// Every object in the backup.
        /// </summary>
        public List<BackupObjectRecord> Objects
        {
            get
            {
                return _Objects;
            }
            set
            {
                _Objects = value ?? new List<BackupObjectRecord>();
            }
        }

        /// <summary>
        /// The function libraries of every script scope, in a backup of the whole node. Exports of earlier versions have none.
        /// Never null.
        /// </summary>
        public List<FunctionLibraryManifest> Functions
        {
            get
            {
                return _Functions;
            }
            set
            {
                _Functions = value ?? new List<FunctionLibraryManifest>();
            }
        }

        #endregion

        #region Private-Members

        private List<FunctionLibraryManifest> _Functions = new List<FunctionLibraryManifest>();
        private Backup _Backup = new Backup();
        private List<ContainerManifest> _Containers = new List<ContainerManifest>();
        private List<BackupObjectRecord> _Objects = new List<BackupObjectRecord>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty export.
        /// </summary>
        public BackupExport()
        {
        }

        #endregion
    }
}
