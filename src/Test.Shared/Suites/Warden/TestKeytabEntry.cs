namespace Test.Shared.Suites.Warden
{
    using System;

    /// <summary>
    /// One key of a keytab <see cref="TestKeytab"/> writes: a principal of a realm, an encryption type, and a key version.
    /// The key bytes are random; such a keytab checks uploads and listings, not ticket acceptance.
    /// </summary>
    public sealed class TestKeytabEntry
    {
        /// <summary>
        /// Realm.
        /// </summary>
        public string Realm { get; }

        /// <summary>
        /// Principal without the realm, components separated by slashes.
        /// </summary>
        public string Principal { get; }

        /// <summary>
        /// Encryption type number.
        /// </summary>
        public int EncryptionType { get; }

        /// <summary>
        /// Key version.
        /// </summary>
        public int KeyVersion { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="realm">Realm.</param>
        /// <param name="principal">Principal.</param>
        /// <param name="encryptionType">Encryption type.</param>
        /// <param name="keyVersion">Key version.</param>
        public TestKeytabEntry(string realm, string principal, int encryptionType, int keyVersion)
        {
            Realm = realm ?? throw new ArgumentNullException(nameof(realm));
            Principal = principal ?? throw new ArgumentNullException(nameof(principal));
            EncryptionType = encryptionType;
            KeyVersion = keyVersion;
        }
    }
}
