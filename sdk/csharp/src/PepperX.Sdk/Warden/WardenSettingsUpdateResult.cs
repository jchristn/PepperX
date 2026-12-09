namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// The outcome of a settings update.
    /// </summary>
    public class WardenSettingsUpdateResult
    {
        #region Public-Members

        /// <summary>
        /// The settings after the update, secrets masked.
        /// </summary>
        public JsonElement? Settings { get; set; } = null;

        /// <summary>
        /// Fields applied without a restart. Never null.
        /// </summary>
        public List<string> AppliedLive
        {
            get
            {
                return _AppliedLive;
            }
            set
            {
                _AppliedLive = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Fields that take effect after a restart. Never null.
        /// </summary>
        public List<string> RestartRequired
        {
            get
            {
                return _RestartRequired;
            }
            set
            {
                _RestartRequired = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Warnings. Never null.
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
        /// Whether the settings file was written.
        /// </summary>
        public bool Persisted { get; set; } = false;

        #endregion

        #region Private-Members

        private List<string> _AppliedLive = new List<string>();
        private List<string> _RestartRequired = new List<string>();
        private List<string> _Warnings = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenSettingsUpdateResult()
        {
        }

        #endregion
    }
}
