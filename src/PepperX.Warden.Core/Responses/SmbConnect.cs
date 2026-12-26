namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// How a tenant's clients connect over SMB now.
    /// </summary>
    public class SmbConnect
    {
        /// <summary>
        /// Whether the tenant offers SMB with a method the system allows.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Whether Warden's SMB listener is on. While it is off nobody can connect.
        /// </summary>
        public bool Listening { get; set; } = false;

        /// <summary>
        /// Sign in with an access key and its secret key.
        /// </summary>
        public bool AccessKey { get; set; } = false;

        /// <summary>
        /// Sign in with a user ID and the user's SMB password.
        /// </summary>
        public bool Password { get; set; } = false;

        /// <summary>
        /// Sign in with a Kerberos ticket.
        /// </summary>
        public bool Kerberos { get; set; } = false;

        /// <summary>
        /// Encryption policy for SMB 3.
        /// </summary>
        public SmbEncryptionEnum Encryption { get; set; } = SmbEncryptionEnum.Preferred;

        /// <summary>
        /// Host names clients connect to. Empty when none are configured: use Warden's own.
        /// </summary>
        public List<string> Hostnames { get; set; } = new List<string>();

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Lowest SMB version accepted.
        /// </summary>
        public string MinDialect { get; set; } = String.Empty;
    }
}
