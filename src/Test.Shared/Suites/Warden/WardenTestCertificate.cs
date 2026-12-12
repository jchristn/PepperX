namespace Test.Shared.Suites.Warden
{
    using System;
    using System.IO;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// Self-signed certificates for 127.0.0.1, generated in the test with <see cref="CertificateRequest"/>, written as a
    /// PFX file or as PEM certificate and key files in a temporary directory that <see cref="Dispose"/> removes.
    /// </summary>
    public sealed class WardenTestCertificate : IDisposable
    {
        /// <summary>
        /// The directory holding the files.
        /// </summary>
        public string Directory { get; }

        /// <summary>
        /// The certificate with its private key.
        /// </summary>
        public X509Certificate2 Certificate { get; }

        /// <summary>
        /// PFX file path.
        /// </summary>
        public string PfxFile { get; }

        /// <summary>
        /// PFX password.
        /// </summary>
        public string PfxPassword { get; } = "pfx-password-for-tests";

        /// <summary>
        /// PEM certificate file path.
        /// </summary>
        public string PemCertificateFile { get; }

        /// <summary>
        /// PEM private key file path (PKCS#8, unencrypted).
        /// </summary>
        public string PemPrivateKeyFile { get; }

        /// <summary>
        /// Create a certificate valid from <paramref name="notBefore"/> to <paramref name="notAfter"/> and write its files.
        /// </summary>
        /// <param name="notBefore">Start of validity.</param>
        /// <param name="notAfter">End of validity.</param>
        public WardenTestCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
        {
            Directory = Path.Combine(Path.GetTempPath(), "warden-tls-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            using (RSA rsa = RSA.Create(2048))
            {
                CertificateRequest request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
                san.AddIpAddress(IPAddress.Loopback);

                // S17: a wildcard name for virtual-hosted requests ({bucket}.s3.localhost), as a deployment needs.
                san.AddDnsName("s3.localhost");
                san.AddDnsName("*.s3.localhost");
                request.CertificateExtensions.Add(san.Build());
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                Certificate = request.CreateSelfSigned(notBefore, notAfter);
                PfxFile = Path.Combine(Directory, "listener.pfx");
                File.WriteAllBytes(PfxFile, Certificate.Export(X509ContentType.Pkcs12, PfxPassword));
                PemCertificateFile = Path.Combine(Directory, "listener.crt");
                File.WriteAllText(PemCertificateFile, Certificate.ExportCertificatePem());
                PemPrivateKeyFile = Path.Combine(Directory, "listener.key");
                File.WriteAllText(PemPrivateKeyFile, rsa.ExportPkcs8PrivateKeyPem());
            }
        }

        /// <summary>
        /// A certificate valid from an hour ago for a day.
        /// </summary>
        /// <returns>The certificate.</returns>
        public static WardenTestCertificate Current()
        {
            return new WardenTestCertificate(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        }

        /// <summary>
        /// Remove the files and release the certificate.
        /// </summary>
        public void Dispose()
        {
            Certificate.Dispose();
            try
            {
                System.IO.Directory.Delete(Directory, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
