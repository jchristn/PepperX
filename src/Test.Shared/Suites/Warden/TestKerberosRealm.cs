namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using OpenCIFS.Client;
    using OpenCIFS.Security;

    /// <summary>
    /// A Kerberos realm without a KDC: it holds the key of one service and makes tickets with it, as a KDC would (RFC 4120 section
    /// 3.3). Whoever holds a keytab can do the same, so it also makes the tickets no KDC would give.
    /// </summary>
    internal sealed class TestKerberosRealm
    {
        /// <summary>
        /// Realm name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The service's keytab, with the key and an RC4 key as Active Directory adds one.
        /// </summary>
        public byte[] Keytab { get; }

        private const int _TicketKeyUsage = 2;
        private const uint _KeyVersion = 3;
        private readonly KerberosPrincipalName _Service;
        private readonly KerberosKey _Key;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Realm name.</param>
        /// <param name="service">Service principal without its realm.</param>
        /// <param name="type">Encryption type of the service's key.</param>
        public TestKerberosRealm(string name, string service, KerberosEncryptionType type = KerberosEncryptionType.Aes256CtsHmacSha196)
        {
            Name = name;
            _Service = new KerberosPrincipalName(KerberosPrincipalName.NameServiceInstance, service.Split('/'));
            _Key = new KerberosKey(type, KerberosCryptography.GenerateRandomKey(type), _KeyVersion);
            byte[] keytab = KerberosKeytab.Write(new List<KerberosKeytabEntry> { new KerberosKeytabEntry(name, _Service, _Key, DateTimeOffset.UtcNow) });
            byte[] rc4 = TestKeytab.Build(new TestKeytabEntry(name, service, 23, (int)_KeyVersion));
            Keytab = new byte[keytab.Length + rc4.Length - 2];
            keytab.CopyTo(Keytab, 0);
            Array.Copy(rc4, 2, Keytab, keytab.Length, rc4.Length - 2);
        }

        /// <summary>
        /// A client's credential with a ticket for the service.
        /// </summary>
        /// <param name="client">Client principal without its realm.</param>
        /// <param name="clientRealm">The client's realm, or null for this one.</param>
        /// <param name="lifetime">How long the ticket is valid from ten hours ago, or null for ten hours from now.</param>
        /// <returns>Credential.</returns>
        public OpenCifsClientCredential Credential(string client, string? clientRealm = null, TimeSpan? lifetime = null)
        {
            DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            DateTimeOffset start = lifetime == null ? now : now.AddHours(-10);
            DateTimeOffset end = lifetime == null ? now.AddHours(10) : start.Add(lifetime.Value);
            KerberosPrincipalName name = new KerberosPrincipalName(KerberosPrincipalName.NamePrincipal, client.Split('/'));
            KerberosKey session = new KerberosKey(_Key.EncryptionType, KerberosCryptography.GenerateRandomKey(_Key.EncryptionType));
            KerberosEncTicketPart part = new KerberosEncTicketPart { SessionKey = session, ClientRealm = clientRealm ?? Name, ClientName = name, AuthTime = start, EndTime = end };
            KerberosTicket ticket = new KerberosTicket
            {
                Realm = Name,
                ServerName = _Service,
                EncryptedPart = new KerberosEncryptedData
                {
                    EncryptionType = (int)_Key.EncryptionType,
                    KeyVersionNumber = _Key.KeyVersionNumber,
                    Cipher = KerberosCryptography.Encrypt(_Key.EncryptionType, _Key.KeyValue.ToArray(), _TicketKeyUsage, KerberosMessageCodec.EncodeEncTicketPart(part))
                }
            };
            return new OpenCifsClientCredential
            {
                AuthenticationMechanism = OpenCifsAuthenticationMechanism.Kerberos,
                KerberosCredential = new KerberosCredential(clientRealm ?? Name, name, Name, _Service, KerberosMessageCodec.EncodeTicket(ticket), session, start, start, end)
            };
        }
    }
}
