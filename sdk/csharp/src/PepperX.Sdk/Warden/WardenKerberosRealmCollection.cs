namespace PepperX.Sdk.Warden
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A tenant's Kerberos realms (<c>/v1.0/tenants/{tenantGuid}/kerberos-realms</c>), their service keytabs, and their
    /// principal mappings. A realm registered by any tenant is refused with 409. The keytab is write only: reads list its
    /// entries without keys. Thread-safe.
    /// </summary>
    public sealed class WardenKerberosRealmCollection : WardenCollection<WardenKerberosRealm, WardenKerberosRealmRequest>
    {
        #region Constructors-and-Factories

        internal WardenKerberosRealmCollection(WardenTransport transport, string tenantPath)
            : base(transport, tenantPath + "/kerberos-realms")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Upload a realm's service keytab, replacing any earlier one. The bytes are sent base64 encoded.
        /// </summary>
        /// <param name="id">Realm ID.</param>
        /// <param name="keytab">The MIT keytab, at most 1 MiB; it must hold an AES key of an <c>nfs/</c> or <c>cifs/</c> principal of the realm.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm with its keytab entries.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenKerberosRealm> UploadKeytabAsync(string id, byte[] keytab, CancellationToken token = default)
        {
            if (keytab == null || keytab.Length == 0) throw new ArgumentNullException(nameof(keytab));
            return UploadKeytabBase64Async(id, Convert.ToBase64String(keytab), token);
        }

        /// <summary>
        /// Upload a realm's service keytab given as base64 text, replacing any earlier one.
        /// </summary>
        /// <param name="id">Realm ID.</param>
        /// <param name="keytabBase64">The MIT keytab, base64 encoded.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm with its keytab entries.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenKerberosRealm> UploadKeytabBase64Async(string id, string keytabBase64, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(keytabBase64)) throw new ArgumentNullException(nameof(keytabBase64));
            WardenKerberosKeytabRequest request = new WardenKerberosKeytabRequest { KeytabBase64 = keytabBase64 };
            return Transport.SendAsync<WardenKerberosRealm>(HttpMethod.Put, ItemPath(id) + "/keytab", request, token);
        }

        /// <summary>
        /// Remove a realm's service keytab.
        /// </summary>
        /// <param name="id">Realm ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task RemoveKeytabAsync(string id, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(id) + "/keytab", null, token);
        }

        /// <summary>
        /// The explicit principal mappings of a realm. Sends no request.
        /// </summary>
        /// <param name="id">Realm ID.</param>
        /// <returns>The realm's principal mappings.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        public WardenKerberosPrincipalMapCollection Principals(string id)
        {
            return new WardenKerberosPrincipalMapCollection(Transport, ItemPath(id), id);
        }

        #endregion
    }
}
