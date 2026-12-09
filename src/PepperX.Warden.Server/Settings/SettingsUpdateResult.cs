namespace PepperX.Warden.Server.Settings
{
    using System.Collections.Generic;
    using System.Text.Json.Nodes;

    /// <summary>
    /// Answer to <c>PUT /v1.0/settings</c> (W15.2): the redacted settings after the update, which changed fields took
    /// effect at once, which need a restart, and any warnings. Refused updates answer 400 with the
    /// <see cref="SettingsFieldError"/> list in the error's details instead.
    /// </summary>
    public class SettingsUpdateResult
    {
        /// <summary>
        /// The redacted settings after the update, with <c>overriddenFields</c>.
        /// </summary>
        public JsonNode? Settings { get; set; } = null;

        /// <summary>
        /// Dotted paths of changed fields applied without a restart.
        /// </summary>
        public List<string> AppliedLive { get; set; } = new List<string>();

        /// <summary>
        /// Dotted paths of changed fields that take effect at the next start.
        /// </summary>
        public List<string> RestartRequired { get; set; } = new List<string>();

        /// <summary>
        /// Warnings, for example a changed field that an environment variable overrides.
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// Whether the change was written to the settings file.
        /// </summary>
        public bool Persisted { get; set; } = false;
    }
}
