namespace PepperX.Sdk.Warden
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A tenant's credentials (<c>/v1.0/tenants/{tenantGuid}/credentials</c>). The secret key is returned once, by
    /// <see cref="CreateAsync"/> and <see cref="RotateAsync"/>; reads show only its last 4 characters. A credential's
    /// rights never exceed its owner's, and it needs a credential scope assignment to use them. Thread-safe.
    /// </summary>
    public sealed class WardenCredentialCollection : WardenPagedCollection<WardenCredential, WardenEnumerationQuery>
    {
        #region Constructors-and-Factories

        internal WardenCredentialCollection(WardenTransport transport, string tenantPath)
            : base(transport, tenantPath + "/credentials")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a credential (without its secret).
        /// </summary>
        /// <param name="id">Credential ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential, or null when it does not exist (404).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request with a status other than 404.</exception>
        public Task<WardenCredential?> ReadAsync(string id, CancellationToken token = default)
        {
            return Transport.ReadAsync<WardenCredential>(ItemPath(id), token);
        }

        /// <summary>
        /// Create a credential. The result carries the secret key, which cannot be read again.
        /// </summary>
        /// <param name="request">The owner (<see cref="WardenCredentialRequest.UserId"/>), name, and mode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential and its secret key.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenCredentialSecret> CreateAsync(WardenCredentialRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<WardenCredentialSecret>(HttpMethod.Put, Path, request, token);
        }

        /// <summary>
        /// Update a credential. Properties left null keep their values.
        /// </summary>
        /// <param name="id">Credential ID.</param>
        /// <param name="request">The fields to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated credential.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenCredential> UpdateAsync(string id, WardenCredentialRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<WardenCredential>(HttpMethod.Put, ItemPath(id), request, token);
        }

        /// <summary>
        /// Delete a credential.
        /// </summary>
        /// <param name="id">Credential ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request, including 404 for a missing credential.</exception>
        public Task DeleteAsync(string id, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(id), null, token);
        }

        /// <summary>
        /// Rotate a credential's secret key. The old secret stops working at once.
        /// </summary>
        /// <param name="id">Credential ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential and its new secret key.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenCredentialSecret> RotateAsync(string id, CancellationToken token = default)
        {
            return Transport.SendAsync<WardenCredentialSecret>(HttpMethod.Post, ItemPath(id) + "/rotate", null, token);
        }

        /// <summary>
        /// The credential's effective permissions.
        /// </summary>
        /// <param name="id">Credential ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The effective permissions.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenEffectivePermissions> PermissionsAsync(string id, CancellationToken token = default)
        {
            return Transport.SendAsync<WardenEffectivePermissions>(HttpMethod.Get, ItemPath(id) + "/permissions", null, token);
        }

        /// <summary>
        /// The TLS client certificates registered on a credential, for NFS over mutual TLS. Sends no request.
        /// </summary>
        /// <param name="id">Credential ID.</param>
        /// <returns>The credential's client certificates.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        public WardenClientCertificateCollection Certificates(string id)
        {
            return new WardenClientCertificateCollection(Transport, ItemPath(id), id);
        }

        #endregion
    }
}
