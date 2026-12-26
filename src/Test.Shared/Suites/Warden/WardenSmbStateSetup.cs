namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Services;
    using Test.Shared.FileProtocols;

    /// <summary>
    /// Two Wardens in front of one cluster, with a tenant whose container <c>open</c> holds the file <c>k</c>.
    /// </summary>
    public sealed class WardenSmbStateSetup : IAsyncDisposable
    {
        /// <summary>
        /// The first Warden and what it runs on.
        /// </summary>
        public WardenSmbFixture Fixture { get; }

        /// <summary>
        /// Tenant.
        /// </summary>
        public Tenant Tenant { get; }

        /// <summary>
        /// A credential that administers the tenant.
        /// </summary>
        public CredentialSecret Admin { get; }

        /// <summary>
        /// A credential that may edit objects.
        /// </summary>
        public CredentialSecret Editor { get; }

        /// <summary>
        /// The second Warden's SMB port.
        /// </summary>
        public int SecondPort { get; }

        /// <summary>
        /// What the nodes call the container.
        /// </summary>
        public string BackendName { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="fixture">Fixture.</param>
        /// <param name="tenant">Tenant.</param>
        /// <param name="admin">Administrator.</param>
        /// <param name="editor">Editor.</param>
        /// <param name="secondPort">The second Warden's port.</param>
        /// <param name="backendName">The container's name on the nodes.</param>
        public WardenSmbStateSetup(WardenSmbFixture fixture, Tenant tenant, CredentialSecret admin, CredentialSecret editor, int secondPort, string backendName)
        {
            Fixture = fixture;
            Tenant = tenant;
            Admin = admin;
            Editor = editor;
            SecondPort = secondPort;
            BackendName = backendName;
        }

        /// <summary>
        /// Connect to the container through the first Warden.
        /// </summary>
        /// <param name="who">Credential.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public Task<SmbTestClient> FirstAsync(CredentialSecret who, CancellationToken token)
        {
            return Fixture.ConnectAsync(who, "open", token);
        }

        /// <summary>
        /// Connect to the container through the second Warden.
        /// </summary>
        /// <param name="who">Credential.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public Task<SmbTestClient> SecondAsync(CredentialSecret who, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(who);
            return SmbTestClient.ConnectAsync(SecondPort, "open", who.Credential.AccessKey, who.SecretKey, token);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Fixture.DisposeAsync();
        }
    }
}
