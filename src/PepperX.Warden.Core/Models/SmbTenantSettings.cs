namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Whether a tenant offers SMB through Warden and how its clients authenticate (archive/FILE_PROTOCOLS_PLAN.md F8, FP10.2c). SMB and
    /// every method start off. Signing is always required and is not a setting.
    /// </summary>
    public class SmbTenantSettings
    {
        /// <summary>
        /// Whether the tenant's containers are offered as SMB shares at all. Needs at least one method.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Whether clients may sign in with an access key and its secret.
        /// </summary>
        public bool AccessKey { get; set; } = false;

        /// <summary>
        /// Whether clients may sign in with a user ID and that user's SMB password.
        /// </summary>
        public bool Password { get; set; } = false;

        /// <summary>
        /// Whether clients may sign in with a Kerberos ticket for a principal that maps to a user in one of the tenant's realms. Needs
        /// <see cref="FileProtocolLimits.SmbKerberosAvailable"/>.
        /// </summary>
        public bool Kerberos { get; set; } = false;

        /// <summary>
        /// Encryption policy for SMB 3.0 and later. Default <see cref="SmbEncryptionEnum.Preferred"/>: a client that can encrypts,
        /// and one that cannot is served signed (FP29.1).
        /// </summary>
        public SmbEncryptionEnum Encryption { get; set; } = SmbEncryptionEnum.Preferred;

        /// <summary>
        /// The methods that are on. Read-only.
        /// </summary>
        public List<SmbAuthMethodEnum> Methods
        {
            get
            {
                List<SmbAuthMethodEnum> methods = new List<SmbAuthMethodEnum>();
                if (AccessKey) methods.Add(SmbAuthMethodEnum.AccessKey);
                if (Password) methods.Add(SmbAuthMethodEnum.Password);
                if (Kerberos) methods.Add(SmbAuthMethodEnum.Kerberos);
                return methods;
            }
        }

        /// <summary>
        /// Whether the tenant accepts a method.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <returns>True when SMB is enabled and the method is on.</returns>
        public bool Accepts(SmbAuthMethodEnum method)
        {
            return Enabled && Methods.Contains(method);
        }

        /// <summary>
        /// A copy.
        /// </summary>
        /// <returns>The copy.</returns>
        public SmbTenantSettings Clone()
        {
            return new SmbTenantSettings { Enabled = Enabled, AccessKey = AccessKey, Password = Password, Kerberos = Kerberos, Encryption = Encryption };
        }

        /// <summary>
        /// One line for audit records and logs.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            if (!Enabled) return "SMB off";
            return "SMB on (" + String.Join(", ", Methods) + "; encryption " + Encryption + ")";
        }
    }
}
