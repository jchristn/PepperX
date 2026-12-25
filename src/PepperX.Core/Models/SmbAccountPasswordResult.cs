namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The answer to a password change.
    /// </summary>
    public class SmbAccountPasswordResult
    {
        /// <summary>
        /// Account name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The generated password, present only when it was generated. It is not shown again.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Password { get; set; } = null;

        /// <summary>
        /// When the password was set, UTC.
        /// </summary>
        public DateTime PasswordSetUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccountPasswordResult()
        {
        }
    }
}
