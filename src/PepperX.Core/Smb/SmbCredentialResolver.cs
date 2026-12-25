namespace PepperX.Core.Smb
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;

    /// <summary>
    /// Gives OpenCIFS the NT one-way function value of the account a client signs in as (NTLMv2), from
    /// <see cref="SmbAccountService"/>. An unknown account, or one without a password, gets null, which fails the session
    /// with STATUS_LOGON_FAILURE.
    /// </summary>
    public sealed class SmbCredentialResolver : IOpenCifsCredentialResolver
    {
        #region Private-Members

        private const string _GuestUserName = SmbFrontend.GuestUserName;
        private readonly SmbFrontend _Frontend;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="frontend">Frontend.</param>
        public SmbCredentialResolver(SmbFrontend frontend)
        {
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async ValueTask<OpenCifsServerCredential?> ResolveAsync(OpenCifsServerCredentialRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            SmbAccountIdentity? identity;
            try
            {
                identity = await _Frontend.Accounts.FindAsync(request.UserName, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Frontend.LogError("SMB account lookup for '" + request.UserName + "' failed", ex);
                return null;
            }
            if (identity == null)
            {
                // With guests allowed, the guest user name signs in as the guest; that is not a refusal.
                if (!(_Frontend.Settings.Smb.AllowGuest && String.Equals(request.UserName, _GuestUserName, StringComparison.OrdinalIgnoreCase)))
                    _Frontend.LogRefusal(request.Workstation, "unknown account '" + request.UserName + "'");
                return null;
            }
            if (identity.NtHash == null)
            {
                _Frontend.LogRefusal(request.Workstation, "account '" + identity.Name + "' has no password");
                return null;
            }
            return OpenCifsServerCredential.FromNtHash(identity.NtHash, identity.Name);
        }

        #endregion
    }
}
