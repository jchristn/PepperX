namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using OpenNFS.Rpc.Security.Kerberos;

    /// <summary>
    /// A Kerberos realm without a KDC: it holds the key of one service and makes tickets with it, as a KDC would (RFC 4120 section
    /// 3.3). Whoever holds a keytab can do the same, so it also makes the tickets no KDC would give.
    /// </summary>
    internal sealed class NfsKerberosRealm
    {
        /// <summary>
        /// Realm name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The service's keytab.
        /// </summary>
        public byte[] Keytab { get; }

        private const int _TicketKeyUsage = 2;
        private readonly KerberosPrincipalName _Service;
        private readonly KerberosKey _Key;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Realm name.</param>
        /// <param name="service">Service principal without its realm.</param>
        /// <param name="type">Encryption type of the service's key.</param>
        public NfsKerberosRealm(string name, string service, KerberosEncryptionType type = KerberosEncryptionType.Aes256CtsHmacSha196)
        {
            Name = name;
            _Service = new KerberosPrincipalName(KerberosPrincipalName.NameServiceInstance, service.Split('/'));
            _Key = new KerberosKey(type, KerberosCryptography.GenerateRandomKey(type), 3);
            Keytab = KerberosKeytab.Write(new List<KerberosKeytabEntry> { new KerberosKeytabEntry(name, _Service, _Key, DateTimeOffset.UtcNow) });
        }

        /// <summary>
        /// A ticket for the service.
        /// </summary>
        /// <param name="client">Client principal without its realm.</param>
        /// <param name="clientRealm">The client's realm, or null for this one.</param>
        /// <param name="lifetime">How long the ticket is valid from ten hours ago, or null for ten hours from now.</param>
        /// <param name="ticketRealm">The realm the ticket says it is from, or null for this one.</param>
        /// <returns>Ticket.</returns>
        public NfsKerberosTicket Issue(string client, string? clientRealm = null, TimeSpan? lifetime = null, string? ticketRealm = null)
        {
            DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            DateTimeOffset start = lifetime == null ? now : now.AddHours(-10);
            KerberosPrincipalName name = new KerberosPrincipalName(KerberosPrincipalName.NamePrincipal, client.Split('/'));
            KerberosKey session = new KerberosKey(_Key.EncryptionType, KerberosCryptography.GenerateRandomKey(_Key.EncryptionType));
            KerberosEncTicketPart part = new KerberosEncTicketPart
            {
                SessionKey = session,
                ClientRealm = clientRealm ?? Name,
                ClientName = name,
                AuthTime = start,
                EndTime = lifetime == null ? now.AddHours(10) : start.Add(lifetime.Value)
            };
            KerberosTicket ticket = new KerberosTicket
            {
                Realm = ticketRealm ?? Name,
                ServerName = _Service,
                EncryptedPart = new KerberosEncryptedData
                {
                    EncryptionType = (int)_Key.EncryptionType,
                    KeyVersionNumber = _Key.KeyVersionNumber,
                    Cipher = KerberosCryptography.Encrypt(_Key.EncryptionType, _Key.KeyValue.ToArray(), _TicketKeyUsage, KerberosMessageCodec.EncodeEncTicketPart(part))
                }
            };
            return new NfsKerberosTicket(ticket, session, clientRealm ?? Name, name);
        }
    }
}
