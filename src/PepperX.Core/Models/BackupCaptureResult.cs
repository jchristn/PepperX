namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// What a driver captured for a backup (D37).
    /// </summary>
    public class BackupCaptureResult
    {
        #region Public-Members

        /// <summary>
        /// Objects recorded.
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>
        /// Bytes of the objects recorded.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Structured-value snapshots written for the backup.
        /// </summary>
        public long SnapshotsWritten { get; set; } = 0;

        /// <summary>
        /// Objects left out, with the reason (for example a value type whose snapshots arrive in a later phase).
        /// Never null.
        /// </summary>
        public List<string> Warnings
        {
            get
            {
                return _Warnings;
            }
            set
            {
                _Warnings = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Extents released while recording the new snapshots (superseded snapshots), already Deleting; the caller
        /// reclaims them. Never null.
        /// </summary>
        public List<Extent> Released
        {
            get
            {
                return _Released;
            }
            set
            {
                _Released = value ?? new List<Extent>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Warnings = new List<string>();
        private List<Extent> _Released = new List<Extent>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public BackupCaptureResult()
        {
        }

        #endregion
    }
}
