namespace PepperX.Warden.Core.Services
{
    /// <summary>
    /// What one run of <see cref="FirstRunSeeder"/> created.
    /// </summary>
    public class FirstRunResult
    {
        /// <summary>
        /// The default account was created by this run.
        /// </summary>
        public bool AccountCreated { get; set; } = false;

        /// <summary>
        /// The default tenant was created by this run.
        /// </summary>
        public bool TenantCreated { get; set; } = false;

        /// <summary>
        /// The bootstrap administrator was created by this run.
        /// </summary>
        public bool AdministratorCreated { get; set; } = false;

        /// <summary>
        /// The administrator's email when <see cref="AdministratorCreated"/>, otherwise null.
        /// </summary>
        public string? AdministratorEmail { get; set; } = null;

        /// <summary>
        /// The password generated for the administrator when none was configured, otherwise null. A secret: the caller
        /// hands it to the operator once (the server writes it to a file readable only by its own user) and never logs it.
        /// </summary>
        public string? GeneratedPassword { get; set; } = null;
    }
}
