namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Settings;

    /// <summary>
    /// The S3 block of <c>GET /v1.0/admin/settings</c> (S3_IMPROVEMENTS_PLAN.md S23.4): the <c>S3</c> settings the node
    /// dashboard shows and edits, and the ones its Connect snippets read. The static credentials are never included.
    /// </summary>
    public class S3SettingsView
    {
        #region Public-Members

        /// <summary>
        /// <c>S3.Region</c>: the region the node reports and the one clients sign for.
        /// </summary>
        public string Region { get; set; } = String.Empty;

        /// <summary>
        /// <c>S3.AllowAnonymous</c>: true when the node accepts unsigned requests.
        /// </summary>
        public bool AllowAnonymous { get; set; } = true;

        /// <summary>
        /// <c>S3.BaseDomains</c>: base domains for virtual-hosted-style addressing (S17), normalized. Applies at the next
        /// start.
        /// </summary>
        public List<string> BaseDomains
        {
            get
            {
                return _BaseDomains;
            }
            set
            {
                _BaseDomains = value ?? new List<string>();
            }
        }

        /// <summary>
        /// <c>S3.CorsOrigins</c>: browser origins allowed by the S3 listener's CORS rules (S20.3). Read only here.
        /// </summary>
        public List<string> CorsOrigins
        {
            get
            {
                return _CorsOrigins;
            }
            set
            {
                _CorsOrigins = value ?? new List<string>();
            }
        }

        /// <summary>
        /// <c>S3.DefaultChecksumAlgorithm</c>: <c>Crc64Nvme</c> or <c>None</c> (S10, D6). Live.
        /// </summary>
        public string DefaultChecksumAlgorithm { get; set; } = "Crc64Nvme";

        /// <summary>
        /// <c>S3.VerifyChunkSignatures</c> (S19). Live.
        /// </summary>
        public bool VerifyChunkSignatures { get; set; } = true;

        /// <summary>
        /// <c>S3.AttestEncryptionAtRest</c> (S15, Q3). Live.
        /// </summary>
        public bool AttestEncryptionAtRest { get; set; } = false;

        /// <summary>
        /// <c>Storage.MaxUserMetadataBytes</c>: the user metadata limit (S06.5), 0 to 8192. Live.
        /// </summary>
        public int MaxUserMetadataBytes { get; set; } = 2048;

        #endregion

        #region Private-Members

        private List<string> _BaseDomains = new List<string>();
        private List<string> _CorsOrigins = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public S3SettingsView()
        {
        }

        /// <summary>
        /// Build from settings.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>View.</returns>
        public static S3SettingsView FromSettings(PepperXSettings settings)
        {
            if (settings == null) return new S3SettingsView();
            return new S3SettingsView
            {
                Region = settings.S3.Region,
                AllowAnonymous = settings.S3.AllowAnonymous,
                BaseDomains = S3.S3VirtualHost.NormalizeAll(settings.S3.BaseDomains),
                CorsOrigins = new List<string>(settings.S3.CorsOrigins),
                DefaultChecksumAlgorithm = settings.S3.DefaultChecksumAlgorithm.ToString(),
                VerifyChunkSignatures = settings.S3.VerifyChunkSignatures,
                AttestEncryptionAtRest = settings.S3.AttestEncryptionAtRest,
                MaxUserMetadataBytes = settings.Storage.MaxUserMetadataBytes
            };
        }

        #endregion
    }
}
