namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.IO;
    using System.Net.Security;
    using System.Security.Authentication;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Terminates TLS on a client connection of a TCP surface (RESP, MCP over TCP). Switchboard relays TCP bytes
    /// unchanged and does not terminate TLS on TCP listeners, so Warden's session handlers wrap the client stream
    /// themselves. Stateless and thread-safe.
    /// </summary>
    public static class TcpTls
    {
        /// <summary>
        /// Perform the server side of the TLS handshake on <paramref name="client"/>.
        /// </summary>
        /// <param name="client">The client stream. Left open when the handshake fails; the session closes it.</param>
        /// <param name="certificate">Server certificate with its private key.</param>
        /// <param name="timeoutMs">Longest wait for the handshake, in milliseconds.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The encrypted stream. Reads and writes of the session go through it.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="IOException">The handshake failed or timed out.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="token"/> was cancelled.</exception>
        public static async Task<SslStream> AuthenticateAsync(Stream client, X509Certificate2 certificate, int timeoutMs, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(certificate);
            SslStream ssl = new SslStream(client, true);
            SslServerAuthenticationOptions options = new SslServerAuthenticationOptions();
            options.ServerCertificate = certificate;
            options.ClientCertificateRequired = false;
            options.CertificateRevocationCheckMode = X509RevocationMode.NoCheck;
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(timeoutMs);
                try
                {
                    await ssl.AuthenticateAsServerAsync(options, limit.Token).ConfigureAwait(false);
                    return ssl;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    await ssl.DisposeAsync().ConfigureAwait(false);
                    throw new IOException("The client did not complete the TLS handshake within " + timeoutMs + " ms.");
                }
                catch (AuthenticationException ex)
                {
                    await ssl.DisposeAsync().ConfigureAwait(false);
                    throw new IOException("TLS handshake failed: " + ex.Message, ex);
                }
                catch
                {
                    await ssl.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
        }
    }
}
