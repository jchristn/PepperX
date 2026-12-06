namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The outcome of restoring a backup.
    /// </summary>
    public class BackupRestoreResult
    {
        #region Public-Members

        /// <summary>The restored backup.</summary>
        public string BackupId { get; set; } = String.Empty;

        /// <summary>Objects restored.</summary>
        public long ObjectsRestored { get; set; } = 0;

        /// <summary>Structured values restored.</summary>
        public long StructuredRestored { get; set; } = 0;

        /// <summary>Objects skipped because they had expired.</summary>
        public long ExpiredSkipped { get; set; } = 0;

        /// <summary>Objects that could not be restored.</summary>
        public long Failed { get; set; } = 0;

        /// <summary>Bytes restored.</summary>
        public long BytesRestored { get; set; } = 0;

        /// <summary>Whether the backup was registered from its export because the database had never seen it.</summary>
        public bool Registered { get; set; } = false;

        /// <summary>Containers restored into.</summary>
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

        /// <summary>Warnings raised during the restore.</summary>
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

        /// <summary>Duration in milliseconds.</summary>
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
