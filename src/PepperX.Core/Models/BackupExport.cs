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
        /// Export format version. Currently 1.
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

        #endregion

        #region Private-Members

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
