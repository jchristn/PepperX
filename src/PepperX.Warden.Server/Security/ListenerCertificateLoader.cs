namespace PepperX.Warden.Server.Security
{
    using System;
    using System.IO;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// Loads one listener's TLS certificate from a PKCS#12 (PFX) file and its password, or from a PEM certificate file
    /// and a PEM private key file, and checks it can serve TLS: it carries a private key and is inside its validity
    /// window. Every problem is a <see cref="WardenConfigurationException"/> that names the setting, so startup stops
    /// with a message the operator can act on. Stateless and thread-safe.
    /// </summary>
    public static class ListenerCertificateLoader
    {
        /// <summary>
        /// Load a listener's certificate.
        /// </summary>
        /// <param name="field">Settings path of the listener for messages, such as <c>DataPlane.Rest</c>.</param>
        /// <param name="ssl">Whether the listener uses TLS. When false, nothing is loaded and null is returned.</param>
        /// <param name="pfxFile">PFX file, or null.</param>
        /// <param name="pfxPassword">PFX password, or null.</param>
        /// <param name="pemCertificateFile">PEM certificate file, or null.</param>
        /// <param name="pemPrivateKeyFile">PEM private key file, or null.</param>
        /// <returns>The certificate with its private key, or null when <paramref name="ssl"/> is false. The caller disposes it.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="field"/> is null or empty.</exception>
        /// <exception cref="WardenConfigurationException">The settings name no certificate, name two, or the files cannot be used.</exception>
        public static X509Certificate2? Load(string field, bool ssl, string? pfxFile, string? pfxPassword, string? pemCertificateFile, string? pemPrivateKeyFile)
        {
            if (String.IsNullOrEmpty(field)) throw new ArgumentNullException(nameof(field));
            if (!ssl) return null;

            bool hasPfx = !String.IsNullOrWhiteSpace(pfxFile);
            bool hasPemCert = !String.IsNullOrWhiteSpace(pemCertificateFile);
            bool hasPemKey = !String.IsNullOrWhiteSpace(pemPrivateKeyFile);
            if (hasPfx && (hasPemCert || hasPemKey))
            {
                throw new WardenConfigurationException(field + " sets both PfxCertificateFile and a PEM certificate; set one of them.");
            }

            if (!hasPfx && !hasPemCert && !hasPemKey)
            {
                throw new WardenConfigurationException(field + ".Ssl is true but no certificate is set: set " + field + ".PfxCertificateFile (and PfxCertificatePassword), or " + field + ".PemCertificateFile and " + field + ".PemPrivateKeyFile.");
            }

            if (!hasPfx && hasPemCert != hasPemKey)
            {
                throw new WardenConfigurationException(field + " needs both PemCertificateFile and PemPrivateKeyFile.");
            }

            X509Certificate2 certificate = hasPfx
                ? LoadPfx(field, pfxFile!, pfxPassword)
                : LoadPem(field, pemCertificateFile!, pemPrivateKeyFile!);
            try
            {
                Check(field, certificate);
            }
            catch
            {
                certificate.Dispose();
                throw;
            }

            return certificate;
        }

        private static X509Certificate2 LoadPfx(string field, string path, string? password)
        {
            RequireFile(field + ".PfxCertificateFile", path);
            X509Certificate2Collection collection;
            try
            {
                collection = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, X509KeyStorageFlags.Exportable);
            }
            catch (CryptographicException ex)
            {
                throw new WardenConfigurationException(field + ".PfxCertificateFile '" + path + "' could not be read (wrong PfxCertificatePassword, or not a PKCS#12 file): " + ex.Message, ex);
            }

            X509Certificate2? leaf = null;
            foreach (X509Certificate2 candidate in collection)
            {
                if (leaf == null && candidate.HasPrivateKey) leaf = candidate;
                else candidate.Dispose();
            }

            if (leaf == null) throw new WardenConfigurationException(field + ".PfxCertificateFile '" + path + "' holds no certificate with a private key.");
            return leaf;
        }

        private static X509Certificate2 LoadPem(string field, string certificatePath, string keyPath)
        {
            RequireFile(field + ".PemCertificateFile", certificatePath);
            RequireFile(field + ".PemPrivateKeyFile", keyPath);
            X509Certificate2 ephemeral;
            try
            {
                ephemeral = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
            }
            catch (Exception ex) when (ex is CryptographicException || ex is ArgumentException)
            {
                throw new WardenConfigurationException(field + ": the PEM certificate '" + certificatePath + "' and private key '" + keyPath + "' could not be loaded (the key must be unencrypted and match the certificate): " + ex.Message, ex);
            }

            // A key read from PEM is ephemeral, which some platforms' TLS stacks cannot use for a server handshake.
            // Exporting and importing it as PKCS#12 gives a key every platform accepts.
            using (ephemeral)
            {
                byte[] pkcs12 = ephemeral.Export(X509ContentType.Pkcs12);
                return X509CertificateLoader.LoadPkcs12(pkcs12, null, X509KeyStorageFlags.Exportable);
            }
        }

        private static void Check(string field, X509Certificate2 certificate)
        {
            if (!certificate.HasPrivateKey) throw new WardenConfigurationException(field + ": the certificate has no private key.");
            DateTime now = DateTime.Now;
            if (now < certificate.NotBefore) throw new WardenConfigurationException(field + ": the certificate is not valid until " + certificate.NotBefore.ToUniversalTime().ToString("u") + ".");
            if (now > certificate.NotAfter) throw new WardenConfigurationException(field + ": the certificate expired at " + certificate.NotAfter.ToUniversalTime().ToString("u") + ".");
        }

        private static void RequireFile(string setting, string path)
        {
            if (!File.Exists(path)) throw new WardenConfigurationException(setting + " '" + path + "' does not exist.");
        }
    }
}
