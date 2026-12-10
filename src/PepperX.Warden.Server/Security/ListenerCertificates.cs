namespace PepperX.Warden.Server.Security
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography.X509Certificates;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// The TLS certificates of the management listener and every enabled data-plane listener whose <c>Ssl</c> is true,
    /// loaded once at start by <see cref="Load"/> (which stops startup with a clear message when one is missing or
    /// unusable). HTTP listeners hand theirs to Watson and Switchboard; the RESP and MCP over TCP handlers terminate TLS
    /// themselves with theirs, since Switchboard relays TCP bytes unchanged. Thread-safe for reads.
    /// </summary>
    public sealed class ListenerCertificates : IDisposable
    {
        /// <summary>
        /// The management listener's certificate, or null when it does not use TLS.
        /// </summary>
        public X509Certificate2? Management { get; private set; } = null;

        private readonly Dictionary<string, X509Certificate2> _Listeners = new Dictionary<string, X509Certificate2>(StringComparer.Ordinal);
        private bool _Disposed = false;

        private ListenerCertificates()
        {
        }

        /// <summary>
        /// Load every certificate the settings call for.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>The certificates. The caller disposes them.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="WardenConfigurationException">A listener with <c>Ssl</c> has no usable certificate.</exception>
        public static ListenerCertificates Load(WardenSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ListenerCertificates certificates = new ListenerCertificates();
            try
            {
                ManagementSettings m = settings.Management;
                certificates.Management = ListenerCertificateLoader.Load("Management", m.Ssl, m.PfxCertificateFile, m.PfxCertificatePassword, m.PemCertificateFile, m.PemPrivateKeyFile);
                certificates.Add(DataPlaneIds.RestListener, "DataPlane.Rest", settings.DataPlane.Rest);
                certificates.Add(DataPlaneIds.S3Listener, "DataPlane.S3", settings.DataPlane.S3);
                certificates.Add(DataPlaneIds.WebsocketListener, "DataPlane.Websockets", settings.DataPlane.Websockets);
                certificates.Add(DataPlaneIds.McpHttpListener, "DataPlane.McpHttp", settings.DataPlane.McpHttp);
                certificates.Add(DataPlaneIds.McpTcpListener, "DataPlane.McpTcp", settings.DataPlane.McpTcp);
                certificates.Add(DataPlaneIds.RespListener, "DataPlane.Resp", settings.DataPlane.Resp);
                return certificates;
            }
            catch
            {
                certificates.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Check that every certificate the settings call for loads, then release them. Used by the bootstrapper so a
        /// bad certificate stops the process with the configuration exit code before anything starts.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="WardenConfigurationException">A listener with <c>Ssl</c> has no usable certificate.</exception>
        public static void Validate(WardenSettings settings)
        {
            using (ListenerCertificates certificates = Load(settings))
            {
            }
        }

        /// <summary>
        /// A data-plane listener's certificate.
        /// </summary>
        /// <param name="listenerId">Listener ID from <see cref="DataPlaneIds"/>.</param>
        /// <returns>The certificate, or null when the listener is disabled or does not use TLS.</returns>
        public X509Certificate2? Listener(string listenerId)
        {
            if (String.IsNullOrEmpty(listenerId)) return null;
            X509Certificate2? certificate;
            return _Listeners.TryGetValue(listenerId, out certificate) ? certificate : null;
        }

        /// <summary>
        /// Release the certificates.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            Management?.Dispose();
            foreach (X509Certificate2 certificate in _Listeners.Values) certificate.Dispose();
            _Listeners.Clear();
        }

        private void Add(string listenerId, string field, ListenerSettings listener)
        {
            if (!listener.Enabled) return;
            X509Certificate2? certificate = ListenerCertificateLoader.Load(field, listener.Ssl, listener.PfxCertificateFile, listener.PfxCertificatePassword, listener.PemCertificateFile, listener.PemPrivateKeyFile);
            if (certificate != null) _Listeners[listenerId] = certificate;
        }
    }
}
