namespace PepperX.Warden.Server.Settings
{
    using System;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// First-run bootstrap (W2.7 seeding, done at W15 startup): on an empty database Warden creates a default account,
    /// the protected system tenant (ID <c>default</c>), and a protected administrator, so a fresh install can be signed in
    /// to. The administrator defaults to <c>admin@pepperx</c> with password <c>password</c>, public development defaults
    /// that must be changed in production. With the password set to an empty string a random one is generated instead
    /// and written once to <see cref="PasswordFile"/> (mode 600 where the platform supports it); it is never logged, and
    /// the log names only the file.
    /// </summary>
    public class BootstrapSettings
    {
        /// <summary>
        /// Create the default records on an empty database. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Put an example container, <c>example</c>, holding one object, <c>hello.txt</c>, in the default tenant
        /// (environment <c>PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA</c>). Default true. Seeded once per database, after
        /// the data plane is ready and a node is healthy, and only while the default tenant has no containers; once
        /// seeded (or skipped because the tenant had containers) it is never created again, even after it is deleted.
        /// Needs <see cref="Enabled"/>.
        /// </summary>
        public bool ExampleData { get; set; } = true;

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
        /// <c>admin@pepperx</c>, a public development default.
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
        /// The bootstrap administrator's password (environment <c>PEPPERX_WARDEN_BOOTSTRAP_PASSWORD</c>). Default
        /// <c>password</c>, a public development default: Warden logs a warning when it creates the administrator with
        /// it. An empty string (or null) generates a random password and writes it to <see cref="PasswordFile"/>.
        /// Redacted in the settings API and logs.
        /// </summary>
        public string? AdministratorPassword { get; set; } = FirstRunOptions.DefaultAdministratorPassword;

        /// <summary>
        /// Where a generated password is written when <see cref="AdministratorPassword"/> is empty. Default <c>data/bootstrap-admin.txt</c>, beside the default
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
        private string _AdministratorEmail = FirstRunOptions.DefaultAdministratorEmail;
        private string _PasswordFile = "data/bootstrap-admin.txt";
    }
}
