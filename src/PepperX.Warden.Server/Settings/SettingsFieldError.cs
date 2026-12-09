namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// One refused field in a settings update.
    /// </summary>
    public class SettingsFieldError
    {
        /// <summary>
        /// Dotted field path, for example <c>Audit.RetentionDays</c>, or a section name when the field is not known.
        /// </summary>
        public string Field { get; set; } = String.Empty;

        /// <summary>
        /// Why it was refused.
        /// </summary>
        public string Message { get; set; } = String.Empty;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SettingsFieldError()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="message">Message.</param>
        public SettingsFieldError(string field, string message)
        {
            Field = field ?? String.Empty;
            Message = message ?? String.Empty;
        }
    }
}
