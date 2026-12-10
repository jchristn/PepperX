namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// What the first-run bootstrap creates (W2.7, moved to W3; seeded through the W15 startup).
    /// </summary>
    public class FirstRunOptions
    {
        /// <summary>
        /// ID of the default account. Fixed, so replicas starting together create it once.
        /// </summary>
        public const string AccountId = "acc_default";

        /// <summary>
        /// ID of the default system tenant. Fixed for the same reason.
        /// </summary>
        public const string TenantId = "default";

        /// <summary>
        /// ID of the default system tenant in databases created by earlier releases. When a tenant with this ID exists, the
        /// seeder does not create <see cref="TenantId"/>.
        /// </summary>
        public const string LegacyTenantId = "ten_default";

        /// <summary>
        /// Default email of the bootstrap administrator. A public development default: change it in production.
        /// </summary>
        public const string DefaultAdministratorEmail = "admin@pepperx";

        /// <summary>
        /// Default password of the bootstrap administrator. A public development default: change it in production.
        /// </summary>
        public const string DefaultAdministratorPassword = "password";

        /// <summary>
        /// ID of the bootstrap administrator. Fixed for the same reason.
        /// </summary>
        public const string AdministratorId = "adm_default";

        /// <summary>
        /// Default account name. Default <c>Default</c>; 1 to 256 characters.
        /// </summary>
        /// <exception cref="ArgumentException">The value is null, empty, or longer than 256 characters.</exception>
        public string AccountName
        {
            get
            {
                return _AccountName;
            }
            set
            {
                _AccountName = Require(value, nameof(AccountName));
            }
        }

        /// <summary>
        /// Default tenant name. Default <c>default</c>; 1 to 256 characters.
        /// </summary>
        /// <exception cref="ArgumentException">The value is null, empty, or longer than 256 characters.</exception>
        public string TenantName
        {
            get
            {
                return _TenantName;
            }
            set
            {
                _TenantName = Require(value, nameof(TenantName));
            }
        }

        /// <summary>
        /// The bootstrap administrator's email. Default <c>admin@pepperx</c> (<see cref="DefaultAdministratorEmail"/>).
        /// </summary>
        /// <exception cref="ArgumentException">The value is null or empty.</exception>
        public string AdministratorEmail
        {
            get
            {
                return _AdministratorEmail;
            }
            set
            {
                _AdministratorEmail = Require(value, nameof(AdministratorEmail));
            }
        }

        /// <summary>
        /// The bootstrap administrator's password. Default <c>password</c> (<see cref="DefaultAdministratorPassword"/>),
        /// a public development default; the seeder logs a warning when it creates the administrator with it. Null or
        /// empty generates a random one instead (returned once in <see cref="FirstRunResult.GeneratedPassword"/>).
        /// </summary>
        public string? AdministratorPassword { get; set; } = DefaultAdministratorPassword;

        /// <summary>
        /// Whether to create the bootstrap administrator. Default true. The server turns it off when it cannot hand a
        /// generated password to the operator, so no administrator is created that nobody can sign in as.
        /// </summary>
        public bool CreateAdministrator { get; set; } = true;

        private string _AccountName = "Default";
        private string _TenantName = "default";
        private string _AdministratorEmail = DefaultAdministratorEmail;

        private static string Require(string? value, string name)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException(name + " is required.", name);
            string trimmed = value.Trim();
            if (trimmed.Length > IdentityRules.MaxNameLength) throw new ArgumentException(name + " is longer than " + IdentityRules.MaxNameLength + " characters.", name);
            return trimmed;
        }
    }
}
