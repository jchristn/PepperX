namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A system administrator (<c>admins</c>).
    /// </summary>
    public class Administrator
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.AdministratorId();

        /// <summary>
        /// Account this administrator manages, or null for every account.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// First name.
        /// </summary>
        public string FirstName { get; set; } = String.Empty;

        /// <summary>
        /// Last name.
        /// </summary>
        public string LastName { get; set; } = String.Empty;

        /// <summary>
        /// Email address, stored lowercase; unique.
        /// </summary>
        public string Email { get; set; } = String.Empty;

        /// <summary>
        /// Password hash (PBKDF2-SHA256, Q2). Never serialized.
        /// </summary>
        [JsonIgnore]
        public string PasswordHash { get; set; } = String.Empty;

        /// <summary>
        /// Password salt. Never serialized.
        /// </summary>
        [JsonIgnore]
        public string PasswordSalt { get; set; } = String.Empty;

        /// <summary>
        /// Password algorithm and parameters. Never serialized.
        /// </summary>
        [JsonIgnore]
        public string PasswordAlgorithm { get; set; } = String.Empty;

        /// <summary>
        /// Telephone, or null.
        /// </summary>
        public string? Telephone { get; set; } = null;

        /// <summary>
        /// Unmanaged JSON the operator keeps with the record (<c>AUTHENTICATION.md</c>, Administrator); Warden never reads inside it.
        /// </summary>
        public string? AdditionalData { get; set; } = null;

        /// <summary>
        /// Protected records cannot be deleted or renamed.
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is in effect.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// Creation time (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last update time (UTC).
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
