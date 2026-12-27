namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Client certificates registered on credentials (archive/FILE_PROTOCOLS_PLAN.md FP9.2). An NFS client presenting a registered
    /// certificate over RPC-with-TLS acts as the credential. Registration pins the certificate by the SHA-256 of its DER
    /// bytes, so trust needs no certificate authority (one can be required as well with <c>DataPlane.Nfs.ClientCaPemFile</c>).
    /// Only public data is accepted and stored. Thread-safe.
    /// </summary>
    public class ClientCertificateService
    {
        /// <summary>
        /// Most certificates one credential may have, so a client can rotate without a gap.
        /// </summary>
        public const int MaxPerCredential = 16;

        /// <summary>
        /// Longest accepted PEM text, in characters.
        /// </summary>
        public const int MaxPemLength = 65536;

        /// <summary>
        /// Longest name.
        /// </summary>
        public const int MaxNameLength = 256;

        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Database.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public ClientCertificateService(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>
        /// Register a certificate on a credential.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The registered certificate.</returns>
        /// <exception cref="IdentityRuleException">The credential does not exist, the PEM is not a usable certificate, it
        /// has expired, it is registered already, or the credential has the most certificates allowed.</exception>
        public async Task<ClientCertificate> RegisterAsync(string tenantId, string credentialId, ClientCertificateRequest request, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(credentialId);
            ArgumentNullException.ThrowIfNull(request);
            Credential credential = await _Database.Credentials.ReadAsync(tenantId, credentialId, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Credential not found.");
            ClientCertificate parsed = Parse(request.CertificatePem);
            if (parsed.NotAfterUtc <= DateTime.UtcNow) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The certificate expired on " + parsed.NotAfterUtc.ToString("u") + ".");
            ClientCertificate? existing = await _Database.ClientCertificates.ReadByThumbprintAsync(parsed.Thumbprint, token).ConfigureAwait(false);
            if (existing != null) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "This certificate is registered already; a certificate names one credential.");
            EnumerationResult<ClientCertificate> page = await _Database.ClientCertificates.EnumerateByCredentialAsync(tenantId, credentialId, new EnumerationQuery { MaxResults = MaxPerCredential + 1 }, token).ConfigureAwait(false);
            if (page.Objects.Count >= MaxPerCredential) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A credential may have at most " + MaxPerCredential + " certificates; remove one first.");
            parsed.TenantId = tenantId;
            parsed.CredentialId = credential.Id;
            parsed.UserId = credential.UserId;
            parsed.Name = Name(request.Name, parsed.Subject);
            parsed.Active = request.Active ?? true;
            return await _Database.ClientCertificates.CreateAsync(parsed, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a certificate of a credential.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="id">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate.</returns>
        /// <exception cref="IdentityRuleException">It does not exist on this credential.</exception>
        public async Task<ClientCertificate> ReadAsync(string tenantId, string credentialId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ClientCertificate? found = await _Database.ClientCertificates.ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (found == null || !String.Equals(found.CredentialId, credentialId, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Certificate not found.");
            return found;
        }

        /// <summary>
        /// List a credential's certificates.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="IdentityRuleException">The credential does not exist.</exception>
        public async Task<EnumerationResult<ClientCertificate>> EnumerateAsync(string tenantId, string credentialId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            if (await _Database.Credentials.ReadAsync(tenantId, credentialId, token).ConfigureAwait(false) == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Credential not found.");
            return await _Database.ClientCertificates.EnumerateByCredentialAsync(tenantId, credentialId, query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change a certificate's name or state.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="id">Certificate.</param>
        /// <param name="request">Request; the PEM is ignored.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate.</returns>
        /// <exception cref="IdentityRuleException">It does not exist, or the name is invalid.</exception>
        public async Task<ClientCertificate> UpdateAsync(string tenantId, string credentialId, string id, ClientCertificateRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            ClientCertificate existing = await ReadAsync(tenantId, credentialId, id, token).ConfigureAwait(false);
            if (request.CertificatePem != null) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A registered certificate cannot be replaced; register the new one and remove the old.");
            if (request.Name != null) existing.Name = Name(request.Name, existing.Subject);
            if (request.Active != null) existing.Active = request.Active.Value;
            return await _Database.ClientCertificates.UpdateAsync(existing, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Certificate not found.");
        }

        /// <summary>
        /// Remove a certificate.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="id">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The removed certificate.</returns>
        /// <exception cref="IdentityRuleException">It does not exist.</exception>
        public async Task<ClientCertificate> DeleteAsync(string tenantId, string credentialId, string id, CancellationToken token = default)
        {
            ClientCertificate existing = await ReadAsync(tenantId, credentialId, id, token).ConfigureAwait(false);
            await _Database.ClientCertificates.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
            return existing;
        }

        /// <summary>
        /// SHA-256 of a certificate's DER bytes, lowercase hex: the registration key.
        /// </summary>
        /// <param name="certificate">Certificate.</param>
        /// <returns>64 hex characters.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="certificate"/> is null.</exception>
        public static string Thumbprint(X509Certificate2 certificate)
        {
            ArgumentNullException.ThrowIfNull(certificate);
            return Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
        }

        /// <summary>
        /// Read a PEM certificate into an unsaved record (thumbprint, subject, issuer, serial, validity, PEM).
        /// </summary>
        /// <param name="pem">PEM text.</param>
        /// <returns>The record.</returns>
        /// <exception cref="IdentityRuleException">The text is missing, too long, holds a private key, or is not a certificate.</exception>
        public static ClientCertificate Parse(string? pem)
        {
            if (String.IsNullOrWhiteSpace(pem)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "certificatePem is required.");
            if (pem.Length > MaxPemLength) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "certificatePem is longer than " + MaxPemLength + " characters.");
            if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "certificatePem holds a private key; send the certificate only and keep the key on the client.");
            X509Certificate2 certificate;
            try
            {
                certificate = X509Certificate2.CreateFromPem(pem);
            }
            catch (CryptographicException ex)
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "certificatePem is not a PEM certificate: " + ex.Message);
            }

            using (certificate)
            {
                ClientCertificate record = new ClientCertificate();
                record.Thumbprint = Thumbprint(certificate);
                record.Subject = certificate.Subject;
                record.Issuer = certificate.Issuer;
                record.SerialNumber = certificate.SerialNumber;
                record.NotBeforeUtc = certificate.NotBefore.ToUniversalTime();
                record.NotAfterUtc = certificate.NotAfter.ToUniversalTime();
                record.CertificatePem = certificate.ExportCertificatePem();
                return record;
            }
        }

        private static string Name(string? requested, string subject)
        {
            string name = requested?.Trim() ?? String.Empty;
            if (name.Length == 0)
            {
                name = subject;
                foreach (string part in subject.Split(','))
                {
                    string trimmed = part.Trim();
                    if (trimmed.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) name = trimmed.Substring(3);
                }
            }

            if (name.Length == 0) name = "certificate";
            if (name.Length > MaxNameLength) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "name is longer than " + MaxNameLength + " characters.");
            return name;
        }
    }
}
