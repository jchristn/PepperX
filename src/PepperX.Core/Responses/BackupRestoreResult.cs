namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The outcome of restoring a backup (D37).
    /// </summary>
    public class BackupRestoreResult
    {
        #region Public-Members

        /// <summary>
        /// Backup identifier.
        /// </summary>
        public string BackupId { get; set; } = String.Empty;

        /// <summary>
        /// Objects restored.
        /// </summary>
        public long ObjectsRestored { get; set; } = 0;

        /// <summary>
        /// Of those, structured values.
        /// </summary>
        public long StructuredRestored { get; set; } = 0;

        /// <summary>
        /// Objects skipped because their expiry has passed since the backup was taken.
        /// </summary>
        public long ExpiredSkipped { get; set; } = 0;

        /// <summary>
        /// Function libraries restored.
        /// </summary>
        public long FunctionLibrariesRestored { get; set; } = 0;

        /// <summary>
        /// Objects that could not be restored (listed in <see cref="Warnings"/>).
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// Bytes of the restored objects.
        /// </summary>
        public long BytesRestored { get; set; } = 0;

        /// <summary>
        /// True when the backup's record was missing and was registered from its export (a database that had not
        /// seen it, as after <c>rehydrate --from-backup</c> on a fresh database).
        /// </summary>
        public bool Registered { get; set; } = false;

        /// <summary>
        /// Names of the containers restored into.
        /// </summary>
        public List<string> Containers
        {
            get
            {
                return _Containers;
            }
            set
            {
                _Containers = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Problems met, one per line, up to 1,000.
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
        /// Duration in milliseconds.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        #endregion

        #region Private-Members

        private List<string> _Containers = new List<string>();
        private List<string> _Warnings = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public BackupRestoreResult()
        {
        }

        #endregion
    }
}
