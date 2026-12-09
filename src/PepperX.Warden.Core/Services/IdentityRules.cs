namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Validation and normalization shared by the identity services.
    /// </summary>
    public static class IdentityRules
    {
        /// <summary>
        /// Longest name or email accepted.
        /// </summary>
        public const int MaxNameLength = 256;

        /// <summary>
        /// Normalize an email address (trimmed, lowercase) and check its shape.
        /// </summary>
        /// <param name="email">Email.</param>
        /// <returns>The normalized address.</returns>
        /// <exception cref="IdentityRuleException">The address is missing or malformed.</exception>
        public static string NormalizeEmail(string? email)
        {
            string value = (email ?? String.Empty).Trim().ToLowerInvariant();
            int at = value.IndexOf('@');
            if (value.Length == 0 || value.Length > MaxNameLength || at < 1 || at != value.LastIndexOf('@') || at == value.Length - 1 || value.Contains(' '))
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A valid email address is required.");
            }

            return value;
        }

        /// <summary>
        /// Trim a required name and check its length.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="what">What the name belongs to, for the message.</param>
        /// <returns>The trimmed name.</returns>
        /// <exception cref="IdentityRuleException">The name is missing or too long.</exception>
        public static string RequireName(string? name, string what)
        {
            string value = (name ?? String.Empty).Trim();
            if (value.Length == 0 || value.Length > MaxNameLength) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A " + what + " name of 1 to " + MaxNameLength + " characters is required.");
            return value;
        }

        /// <summary>
        /// Hash a new password after checking its length.
        /// </summary>
        /// <param name="password">Password.</param>
        /// <param name="options">Options.</param>
        /// <returns>The stored form.</returns>
        /// <exception cref="IdentityRuleException">The password is too short.</exception>
        public static PasswordHash HashPassword(string? password, IdentityOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (String.IsNullOrEmpty(password) || password.Length < options.MinimumPasswordLength) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The password must be at least " + options.MinimumPasswordLength + " characters.");
            return PasswordHasher.Hash(password, options.PasswordIterations);
        }

        /// <summary>
        /// Throw <see cref="IdentityRuleEnum.NotFound"/> when a record is null.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="record">Record.</param>
        /// <param name="what">What was looked up, for the message.</param>
        /// <returns>The record.</returns>
        /// <exception cref="IdentityRuleException">The record is null.</exception>
        public static T Found<T>(T? record, string what) where T : class
        {
            if (record == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, what + " not found.");
            return record;
        }
    }
}
