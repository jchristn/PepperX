namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// First-run bootstrap (W2.7 seeding, done at W15 startup): on an empty database Warden creates a default account,
    /// the protected system tenant, and a protected administrator, so a fresh install can be signed in to. With no
    /// configured password a random one is generated and written once to <see cref="PasswordFile"/> (mode 600 where the
    /// platform supports it); it is never logged, and the log names only the file.
    /// </summary>
    public class BootstrapSettings
    {
        /// <summary>
        /// Create the default records on an empty database. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Default account name. Default <c>Default</c>.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string AccountName
        {
            get
            {
                return _AccountName;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(AccountName));
                _AccountName = value.Trim();
            }
        }

        /// <summary>
        /// Default tenant name. Default <c>default</c>.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string TenantName
        {
            get
            {
                return _TenantName;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(TenantName));
                _TenantName = value.Trim();
            }
        }

        /// <summary>
        /// The bootstrap administrator's email (environment <c>PEPPERX_WARDEN_BOOTSTRAP_EMAIL</c>). Default
        /// <c>admin@pepperx.warden</c>.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string AdministratorEmail
        {
            get
            {
                return _AdministratorEmail;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(AdministratorEmail));
                _AdministratorEmail = value.Trim();
            }
        }

        /// <summary>
        /// The bootstrap administrator's password (environment <c>PEPPERX_WARDEN_BOOTSTRAP_PASSWORD</c>), or null to
        /// generate one. Redacted in the settings API and logs. Default null.
        /// </summary>
        public string? AdministratorPassword { get; set; } = null;

        /// <summary>
        /// Where a generated password is written. Default <c>data/bootstrap-admin.txt</c>, beside the default
        /// database. Delete the file after the first sign-in.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string PasswordFile
        {
            get
            {
                return _PasswordFile;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(PasswordFile));
                _PasswordFile = value.Trim();
            }
        }

        private string _AccountName = "Default";
        private string _TenantName = "default";
        private string _AdministratorEmail = "admin@pepperx.warden";
        private string _PasswordFile = "data/bootstrap-admin.txt";
    }
}
