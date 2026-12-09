namespace PepperX.Warden.Core.Security
{
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The one authentication scheme a request presented (W4.2), and its material. Secret material is held only for
    /// the duration of authentication and never logged.
    /// </summary>
    public class PresentedCredentials
    {
        /// <summary>
        /// The scheme, or null for an anonymous request.
        /// </summary>
        public AuthSchemeEnum? Scheme { get; set; } = null;

        /// <summary>
        /// Session token (bearer or <c>x-token</c>).
        /// </summary>
        public string? Token { get; set; } = null;

        /// <summary>
        /// <c>x-email</c>.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// <c>x-password</c>.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// <c>x-access-key</c>.
        /// </summary>
        public string? AccessKey { get; set; } = null;

        /// <summary>
        /// <c>x-secret-key</c>.
        /// </summary>
        public string? SecretKey { get; set; } = null;

        /// <summary>
        /// <c>x-signature</c>.
        /// </summary>
        public string? Signature { get; set; } = null;

        /// <summary>
        /// <c>x-api-key</c>.
        /// </summary>
        public string? ApiKey { get; set; } = null;

        /// <summary>
        /// Why the request is malformed (a 400), or null.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Whether the scheme carries a secret (<c>x-password</c> or <c>x-secret-key</c>), which needs TLS (W4.11).
        /// </summary>
        public bool CarriesSecret
        {
            get
            {
                return Password != null || SecretKey != null;
            }
        }
    }
}
