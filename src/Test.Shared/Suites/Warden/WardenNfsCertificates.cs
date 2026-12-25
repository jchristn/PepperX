namespace Test.Shared.Suites.Warden
{
    using System;
    using System.IO;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// Certificates for the Warden NFS tests: a self-signed server certificate written as PEM files for
    /// <c>DataPlane.Nfs.PemCertificateFile</c>, and self-signed client certificates (ECDSA P-256) with their private keys, whose
    /// PEM is what a tenant administrator registers on a credential.
    /// </summary>
    public static class WardenNfsCertificates
    {
        #region Private-Members

        private const int _ServerKeyBits = 2048;
        private const int _ValidDays = 30;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write a self-signed server certificate for <c>localhost</c> and 127.0.0.1 to a directory.
        /// </summary>
        /// <param name="directory">Directory; created when missing.</param>
        /// <param name="certificateFile">The certificate PEM file.</param>
        /// <param name="keyFile">The private key PEM file.</param>
        public static void WriteServer(string directory, out string certificateFile, out string keyFile)
        {
            ArgumentException.ThrowIfNullOrEmpty(directory);
            Directory.CreateDirectory(directory);
            using (RSA key = RSA.Create(_ServerKeyBits))
            {
                CertificateRequest request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                SubjectAlternativeNameBuilder names = new SubjectAlternativeNameBuilder();
                names.AddDnsName("localhost");
                names.AddIpAddress(System.Net.IPAddress.Loopback);
                request.CertificateExtensions.Add(names.Build());
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                using (X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(_ValidDays)))
                {
                    certificateFile = Path.Combine(directory, "server.pem");
                    keyFile = Path.Combine(directory, "server.key");
                    File.WriteAllText(certificateFile, certificate.ExportCertificatePem());
                    File.WriteAllText(keyFile, key.ExportPkcs8PrivateKeyPem());
                }
            }
        }

        /// <summary>
        /// A self-signed client certificate with its private key.
        /// </summary>
        /// <param name="commonName">Subject common name.</param>
        /// <returns>The certificate; dispose it.</returns>
        public static X509Certificate2 NewClient(string commonName)
        {
            ArgumentException.ThrowIfNullOrEmpty(commonName);
            using (ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                CertificateRequest request = new CertificateRequest("CN=" + commonName, key, HashAlgorithmName.SHA256);
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, false));
                using (X509Certificate2 created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(_ValidDays)))
                {
                    // A PFX round trip gives a key SslStream can use on every platform.
                    return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
                }
            }
        }

        /// <summary>
        /// Write a client certificate and its private key as PEM files (for the kernel client harness).
        /// </summary>
        /// <param name="certificate">Certificate with its private key.</param>
        /// <param name="certificateFile">Certificate PEM file to write.</param>
        /// <param name="keyFile">Private key PEM file to write.</param>
        public static void WriteClient(X509Certificate2 certificate, string certificateFile, string keyFile)
        {
            ArgumentNullException.ThrowIfNull(certificate);
            File.WriteAllText(certificateFile, certificate.ExportCertificatePem());
            using (ECDsa? key = certificate.GetECDsaPrivateKey())
            {
                if (key == null) throw new ArgumentException("The certificate has no ECDSA private key.", nameof(certificate));
                File.WriteAllText(keyFile, key.ExportPkcs8PrivateKeyPem());
            }
        }

        #endregion
    }
}
