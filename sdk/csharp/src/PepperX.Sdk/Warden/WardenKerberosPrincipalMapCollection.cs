namespace PepperX.Sdk.Warden
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The explicit principal mappings of one Kerberos realm
    /// (<c>/v1.0/tenants/{tenantGuid}/kerberos-realms/{realmGuid}/principals</c>). Mappings are created and deleted, never
    /// updated. A principal mapped already is refused with 409; an unknown user with 404. Obtain one from
    /// <see cref="WardenKerberosRealmCollection.Principals(string)"/>. Thread-safe.
    /// </summary>
    public sealed class WardenKerberosPrincipalMapCollection : WardenPagedCollection<WardenKerberosPrincipalMap, WardenEnumerationQuery>
    {
        #region Public-Members

        /// <summary>
        /// Realm ID.
        /// </summary>
        public string RealmId { get; }

        #endregion

        #region Constructors-and-Factories

        internal WardenKerberosPrincipalMapCollection(WardenTransport transport, string realmPath, string realmId)
            : base(transport, realmPath + "/principals")
        {
            RealmId = realmId;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a principal mapping.
        /// </summary>
        /// <param name="id">Mapping ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping, or null when it does not exist (404).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request with a status other than 404.</exception>
        public Task<WardenKerberosPrincipalMap?> ReadAsync(string id, CancellationToken token = default)
        {
            return Transport.ReadAsync<WardenKerberosPrincipalMap>(ItemPath(id), token);
        }

        /// <summary>
        /// Map a principal to a user.
        /// </summary>
        /// <param name="request">The principal (without the realm) and the user.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created mapping.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenKerberosPrincipalMap> CreateAsync(WardenKerberosPrincipalMapRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<WardenKerberosPrincipalMap>(HttpMethod.Put, Path, request, token);
        }

        /// <summary>
        /// Delete a principal mapping.
        /// </summary>
        /// <param name="id">Mapping ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request, including 404 for a missing mapping.</exception>
        public Task DeleteAsync(string id, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(id), null, token);
        }

        #endregion
    }
}
