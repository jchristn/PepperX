namespace PepperX.Sdk.Warden
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A tenant's file-protocol settings (<c>/v1.0/tenants/{tenantGuid}/file-protocols</c>): whether it offers NFS and
    /// how NFS clients authenticate. Tenant administrators and system administrators may change them; a principal with
    /// tenant read rights may read them. What connecting needs is open to anyone of the tenant. Thread-safe.
    /// </summary>
    public sealed class WardenFileProtocolsClient
    {
        #region Public-Members

        /// <summary>
        /// The settings' path below the management base URL.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// The files that NFS and SMB clients have open in the tenant's containers and the byte ranges they have locked, with
        /// their release.
        /// </summary>
        public WardenFileHoldCollection Holds { get; }

        #endregion

        #region Private-Members

        private readonly WardenTransport _Transport;

        #endregion

        #region Constructors-and-Factories

        internal WardenFileProtocolsClient(WardenTransport transport, string tenantPath)
        {
            _Transport = transport ?? throw new ArgumentNullException(nameof(transport));
            Path = tenantPath + "/file-protocols";
            Holds = new WardenFileHoldCollection(transport, Path + "/holds");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the tenant's file-protocol settings, with what the system allows.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings.</returns>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenTenantFileProtocols> ReadAsync(CancellationToken token = default)
        {
            return _Transport.SendAsync<WardenTenantFileProtocols>(HttpMethod.Get, Path, null, token);
        }

        /// <summary>
        /// Read what connecting needs: the methods in force, host names, ports, and SMB encryption. Any principal of the
        /// tenant may, whatever its roles.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>How to connect.</returns>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenFileProtocolsConnect> ReadConnectAsync(CancellationToken token = default)
        {
            return _Transport.SendAsync<WardenFileProtocolsConnect>(HttpMethod.Get, Path + "/connect", null, token);
        }

        /// <summary>
        /// Change the tenant's file-protocol settings. Properties left null keep their values. Enabling NFS needs TLS or
        /// Kerberos to be on (AUTH_SYS alone is never accepted), and a method the system does not allow cannot be turned on;
        /// either is refused with 400.
        /// </summary>
        /// <param name="request">The fields to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated settings.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenTenantFileProtocols> UpdateAsync(WardenTenantFileProtocolsRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return _Transport.SendAsync<WardenTenantFileProtocols>(HttpMethod.Put, Path, request, token);
        }

        #endregion
    }
}
