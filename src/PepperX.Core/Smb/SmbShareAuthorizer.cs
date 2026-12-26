namespace PepperX.Core.Smb
{
    using System;
    using System.Diagnostics;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Decides a tree connect to one share (design/files/DX.md "SMB shares"): the client's network, the share's account list,
    /// guest access, required encryption, and read-only. Reads the share as it is now, so a change applies to the next tree
    /// connect.
    /// </summary>
    public sealed class SmbShareAuthorizer : IOpenCifsShareAuthorizer
    {
        #region Private-Members

        private const string _Operation = "TREE_CONNECT";
        private const int _Allowed = 200;
        private const int _Refused = 403;
        private readonly SmbFrontend _Frontend;
        private readonly SmbFileSystem _FileSystem;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="frontend">Frontend.</param>
        /// <param name="fileSystem">The share's file system, which holds the share as it is now.</param>
        public SmbShareAuthorizer(SmbFrontend frontend, SmbFileSystem fileSystem)
        {
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
            _FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async ValueTask<OpenCifsShareAuthorizationResult> AuthorizeAsync(OpenCifsShareAuthorizationRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            long start = Stopwatch.GetTimestamp();
            Activity? span = FileOperationTelemetry.Start(FileOperationTelemetry.Smb, _Operation);
            SmbShare share = _FileSystem.Share;
            IPAddress? address = request.ClientEndPoint?.Address;
            string client = address?.ToString() ?? "unknown";
            string? refusal = Refusal(share, request, address);
            if (refusal != null)
            {
                _Frontend.LogTreeRefusal(share.Name, client, refusal);
                _Frontend.Record(_Operation, share.ContainerName, _Refused, start, 0, 0, span, null, client);
                return OpenCifsShareAuthorizationResult.Denied;
            }

            bool readOnly = share.ReadOnly || (request.Identity.IsGuest && share.GuestAccess == SmbGuestAccessEnum.ReadOnly);
            _Frontend.NoteClient(share, client);
            await _Frontend.WaitForLostConnectionsAsync(cancellationToken).ConfigureAwait(false);
            _Frontend.Record(_Operation, share.ContainerName, _Allowed, start, 0, 0, span, null, client);
            return readOnly ? OpenCifsShareAuthorizationResult.ReadOnly : OpenCifsShareAuthorizationResult.ReadWrite;
        }

        #endregion

        #region Private-Methods

        private string? Refusal(SmbShare share, OpenCifsShareAuthorizationRequest request, IPAddress? address)
        {
            if (_FileSystem.Revoked) return "the share was deleted";
            if (!SmbShareService.AllowsClient(share, address)) return "address not in ClientNetworks";
            if (request.Identity.IsAnonymous) return "anonymous sessions are not accepted";
            if (request.Identity.IsGuest)
            {
                if (!_Frontend.Settings.Smb.AllowGuest) return "guest access off";
                if (share.GuestAccess == SmbGuestAccessEnum.None) return "guest access off for the share";
            }
            else if (share.Accounts != null)
            {
                string user = request.Identity.Principal ?? request.Identity.UserName;
                bool listed = false;
                foreach (string account in share.Accounts)
                {
                    if (String.Equals(account, user, StringComparison.OrdinalIgnoreCase))
                    {
                        listed = true;
                        break;
                    }
                }
                if (!listed) return "account '" + user + "' is not in the share's Accounts";
            }
            if (share.Encryption == SmbEncryptionEnum.Required && !request.IsEncrypted) return "the share requires encryption";
            return null;
        }

        #endregion
    }
}
