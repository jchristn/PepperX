namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// Backup retention (D37, settings section <c>Backups</c>). Backups are Durable-mode only; in Memory mode these
    /// settings are accepted and ignored. Retention runs in the janitor: a completed backup is deleted once it is
    /// older than <see cref="RetentionDays"/>, or once more than <see cref="MaxBackups"/> newer completed backups
    /// exist. Deleting a backup releases its extents; those no live object uses are reclaimed.
    /// </summary>
    public class BackupSettings
    {
        #region Public-Members

        /// <summary>
        /// Days a completed backup is kept. <c>0</c> keeps backups until deleted (or until
        /// <see cref="MaxBackups"/> pushes them out). Clamped to the range 0 to 36,500. Default 0. Applied to a
        /// backup when it is created (its expiry time); a create request may set its own.
        /// </summary>
        public int RetentionDays
        {
            get
            {
                return _RetentionDays;
            }
            set
            {
                _RetentionDays = Math.Clamp(value, 0, 36500);
            }
        }

        /// <summary>
        /// Most completed backups kept; the oldest beyond it are deleted. <c>0</c> for no limit. Clamped to the
        /// range 0 to 100,000. Default 0.
        /// </summary>
        public int MaxBackups
        {
            get
            {
                return _MaxBackups;
            }
            set
            {
                _MaxBackups = Math.Clamp(value, 0, 100000);
            }
        }

        /// <summary>
        /// Seconds a backup may stay in the Creating state without progress before the janitor marks it failed
        /// (its node died). Clamped to the range 60 to 86,400. Default 900.
        /// </summary>
        public int StaleCreatingSeconds
        {
            get
            {
                return _StaleCreatingSeconds;
            }
            set
            {
                _StaleCreatingSeconds = Math.Clamp(value, 60, 86400);
            }
        }

        #endregion

        #region Private-Members

        private int _RetentionDays = 0;
        private int _MaxBackups = 0;
        private int _StaleCreatingSeconds = 900;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate default backup settings.
        /// </summary>
        public BackupSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate the section. Every field is clamped on assignment, so this only reports combinations that
        /// cannot work; there are none today.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            error = null;
            return true;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public BackupSettings Clone()
        {
            return new BackupSettings
            {
                RetentionDays = _RetentionDays,
                MaxBackups = _MaxBackups,
                StaleCreatingSeconds = _StaleCreatingSeconds
            };
        }

        #endregion
    }
}
