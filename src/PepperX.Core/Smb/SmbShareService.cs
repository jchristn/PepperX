namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// SMB shares of the controllers (archive/FILE_PROTOCOLS_PLAN.md FP8.2, design/files/DX.md "SMB shares"): validation, storage, and the
    /// current path of each shared folder. Every controller of a cluster serves every share. Thread-safe.
    /// </summary>
    public sealed class SmbShareService
    {
        #region Public-Members

        /// <summary>
        /// Longest share name.
        /// </summary>
        public const int MaxNameLength = 80;

        /// <summary>
        /// Most client networks on one share.
        /// </summary>
        public const int MaxClientNetworks = 64;

        #endregion

        #region Private-Members

        private const string _Header = "[SmbShareService] ";
        private const string _ForbiddenNameCharacters = "\\/:*?\"<>|";

        private readonly IMetadataDatabaseDriver _Db;
        private readonly FileSystemApiService _FileSystem;
        private readonly SmbAccountService _Accounts;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule? _Logging;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata driver.</param>
        /// <param name="fileSystem">Filesystem API service, to resolve shared folders.</param>
        /// <param name="accounts">Account service, to check share account lists.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging, or null.</param>
        public SmbShareService(IMetadataDatabaseDriver db, FileSystemApiService fileSystem, SmbAccountService accounts, PepperXSettings settings, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _Accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a share name is valid: 1 to 80 characters, none of <c>\ / : * ? " &lt; &gt; |</c> or control characters, not
        /// ending in <c>.</c>, a space, or <c>$</c>.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidName(string? name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > MaxNameLength) return false;
            foreach (char c in name)
            {
                if (Char.IsControl(c) || _ForbiddenNameCharacters.IndexOf(c) >= 0) return false;
            }
            char last = name[name.Length - 1];
            return last != '.' && last != ' ' && last != '$';
        }

        /// <summary>
        /// Every live share, with its container name and current folder path. Shares of deleted containers are dropped
        /// (and deleted, where the database did not delete them with the container).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Shares.</returns>
        public async Task<List<SmbShare>> ListAsync(CancellationToken token = default)
        {
            List<SmbShare> ret = new List<SmbShare>();
            Dictionary<string, Container?> containers = new Dictionary<string, Container?>(StringComparer.Ordinal);
            foreach (SmbShare share in await Methods.ListSharesAsync(token).ConfigureAwait(false))
            {
                if (!containers.TryGetValue(share.ContainerId, out Container? container))
                {
                    container = await _Db.Containers.ReadByIdAsync(share.ContainerId, token).ConfigureAwait(false);
                    containers[share.ContainerId] = container;
                }
                if (container == null)
                {
                    await Methods.DeleteShareAsync(share.Id, token).ConfigureAwait(false);
                    _Logging?.Info(_Header + "share " + share.Name + " deleted with its container");
                    continue;
                }
                await FillAsync(share, container, token).ConfigureAwait(false);
                ret.Add(share);
            }
            return ret;
        }

        /// <summary>
        /// One live share by name (ignoring case), or null.
        /// </summary>
        /// <param name="name">Share name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share, or null.</returns>
        public async Task<SmbShare?> FindByNameAsync(string name, CancellationToken token = default)
        {
            foreach (SmbShare share in await ListAsync(token).ConfigureAwait(false))
            {
                if (String.Equals(share.Name, name, StringComparison.OrdinalIgnoreCase)) return share;
            }
            return null;
        }

        /// <summary>
        /// List shares by name.
        /// </summary>
        /// <param name="query">Query, or null for the first 100.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public async Task<EnumerationResult<SmbShare>> EnumerateAsync(SmbShareQuery? query, CancellationToken token = default)
        {
            query ??= new SmbShareQuery();
            List<SmbShare> all = await ListAsync(token).ConfigureAwait(false);
            if (!String.IsNullOrEmpty(query.Container)) all.RemoveAll(share => !String.Equals(share.ContainerName, query.Container, StringComparison.Ordinal));
            return SmbPaging.Page(all, share => share.Name, query);
        }

        /// <summary>
        /// One share.
        /// </summary>
        /// <param name="id">Share ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share.</returns>
        public async Task<SmbShare> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentException("The share ID is required.");
            SmbShare share = await Methods.ReadShareAsync(id, token).ConfigureAwait(false) ?? throw NotFound(id);
            Container container = await _Db.Containers.ReadByIdAsync(share.ContainerId, token).ConfigureAwait(false) ?? throw NotFound(id);
            await FillAsync(share, container, token).ConfigureAwait(false);
            return share;
        }

        /// <summary>
        /// Create a share.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share, with warnings.</returns>
        public async Task<SmbShare> CreateAsync(SmbShareRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            DateTime now = DateTime.UtcNow;
            SmbShare share = new SmbShare { Id = IdGenerator.GenerateSmbShareId(), CreatedUtc = now, LastUpdateUtc = now };
            await ApplyAsync(share, request, token).ConfigureAwait(false);
            try
            {
                await Methods.CreateShareAsync(share, token).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                throw new PepperXException(ApiErrorEnum.Conflict, 409, ex.Message, ex);
            }
            _Logging?.Info(_Header + "share " + share.Name + " created on " + share.ContainerName + "/" + share.Path);
            share.Warnings = WarningsOf(share);
            return share;
        }

        /// <summary>
        /// Replace a share.
        /// </summary>
        /// <param name="id">Share ID.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share, with warnings.</returns>
        public async Task<SmbShare> UpdateAsync(string id, SmbShareRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            SmbShare share = await ReadAsync(id, token).ConfigureAwait(false);
            await ApplyAsync(share, request, token).ConfigureAwait(false);
            share.LastUpdateUtc = DateTime.UtcNow;
            try
            {
                if (!await Methods.UpdateShareAsync(share, token).ConfigureAwait(false)) throw NotFound(id);
            }
            catch (InvalidOperationException ex)
            {
                throw new PepperXException(ApiErrorEnum.Conflict, 409, ex.Message, ex);
            }
            _Logging?.Info(_Header + "share " + share.Name + " updated");
            share.Warnings = WarningsOf(share);
            return share;
        }

        /// <summary>
        /// Delete a share. Clients already connected to it are refused from their next request.
        /// </summary>
        /// <param name="id">Share ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentException("The share ID is required.");
            if (!await Methods.DeleteShareAsync(id, token).ConfigureAwait(false)) throw NotFound(id);
            _Logging?.Info(_Header + "share " + id + " deleted");
        }

        /// <summary>
        /// Record the last client of a share. Failures are logged, not thrown.
        /// </summary>
        /// <param name="id">Share ID.</param>
        /// <param name="address">Client address.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task TouchAsync(string id, string address, CancellationToken token = default)
        {
            try
            {
                await Methods.TouchShareAsync(id, address, DateTime.UtcNow, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Debug(_Header + "could not record the last client of share " + id + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Whether an address is in one of the share's client networks.
        /// </summary>
        /// <param name="share">Share.</param>
        /// <param name="address">Client address, or null when unknown.</param>
        /// <returns>True when allowed.</returns>
        public static bool AllowsClient(SmbShare share, IPAddress? address)
        {
            ArgumentNullException.ThrowIfNull(share);
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            foreach (string text in share.ClientNetworks)
            {
                if (NfsExportService.TryParseNetwork(text, out IPNetwork network) && network.Contains(address)) return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private ISmbMethods Methods
        {
            get
            {
                return _Db.Smb ?? throw new NotSupportedInModeException(_Db.DatabaseType == DatabaseTypeEnum.Memory ? ServerModeEnum.Memory : ServerModeEnum.Durable, "This database driver keeps no SMB shares.");
            }
        }

        private async Task FillAsync(SmbShare share, Container container, CancellationToken token)
        {
            share.ContainerName = container.Name;
            if (share.FolderObjectId == container.RootObjectId || share.FolderObjectId == 0)
            {
                share.Path = String.Empty;
                return;
            }
            INamespaceMethods? names = _Db.Namespace;
            string? path = names != null ? await names.PathOfAsync(container.Id, share.FolderObjectId, token).ConfigureAwait(false) : null;
            if (path != null) share.Path = path;
        }

        private async Task ApplyAsync(SmbShare share, SmbShareRequest request, CancellationToken token)
        {
            string containerName = request.ContainerName ?? throw Field("ContainerName is required.", "ContainerName");
            Container container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException(containerName);
            string name = request.Name ?? containerName;
            if (!IsValidName(name))
                throw Field("Name '" + name + "' is not a share name. Use 1 to " + MaxNameLength + " characters, none of \\ / : * ? \" < > | or control characters, not ending in '.', a space, or '$'.", "Name");

            string path = (request.Path ?? String.Empty).Trim('/');
            long folderId = container.RootObjectId;
            if (path.Length > 0)
            {
                FileResolution resolved = await _FileSystem.ResolveAsync(container.Name, path, false, token).ConfigureAwait(false);
                if (resolved.Object.Kind != FileKindEnum.Directory)
                    throw new PepperXException(ApiErrorEnum.NotADirectory, 409, "Path '" + path + "' in container '" + container.Name + "' is not a folder. Share a folder.");
                folderId = resolved.Object.ObjectId;
                path = resolved.Path;
            }

            List<string> networks = new List<string>();
            if (request.ClientNetworks == null || request.ClientNetworks.Count == 0)
                throw Field("ClientNetworks needs 1 to " + MaxClientNetworks + " CIDR ranges, for example 10.0.4.0/24.", "ClientNetworks");
            if (request.ClientNetworks.Count > MaxClientNetworks)
                throw Field("ClientNetworks lists " + request.ClientNetworks.Count + " ranges; the most is " + MaxClientNetworks + ".", "ClientNetworks");
            foreach (string text in request.ClientNetworks)
            {
                if (!NfsExportService.TryParseNetwork(text, out IPNetwork network))
                    throw Field("'" + text + "' is not a CIDR range or an address. Use a range such as 10.0.4.0/24 or fd00::/8, or one address.", "ClientNetworks");
                networks.Add(network.ToString());
            }

            List<string>? accounts = null;
            if (request.Accounts != null)
            {
                if (request.Accounts.Count == 0) throw Field("Accounts is an empty list, which no one could use. Leave it out (null) for every account.", "Accounts");
                accounts = new List<string>();
                foreach (string account in request.Accounts)
                {
                    if (!await _Accounts.ExistsAsync(account, token).ConfigureAwait(false))
                        throw new FileSystemException(ApiErrorEnum.NotFound, 404, "SMB account '" + account + "' does not exist. Create it first, or remove it from Accounts.", new Dictionary<string, object> { { "Field", "Accounts" }, { "Account", account } });
                    if (!accounts.Contains(account, StringComparer.OrdinalIgnoreCase)) accounts.Add(account);
                }
            }

            share.Name = name;
            share.ContainerId = container.Id;
            share.ContainerName = container.Name;
            share.Path = path;
            share.FolderObjectId = folderId;
            share.ClientNetworks = networks;
            share.ReadOnly = request.ReadOnly;
            share.Accounts = accounts;
            share.GuestAccess = request.GuestAccess;
            share.Encryption = request.Encryption;
            share.WriteThroughAlways = request.WriteThroughAlways;
        }

        private List<string>? WarningsOf(SmbShare share)
        {
            List<string> warnings = new List<string>();
            if (!_Settings.Smb.Enabled)
                warnings.Add("SMB is off on this controller (Smb.Enabled is false). The share is saved; clients can connect after Smb.Enabled is set to true and the controller restarts.");
            if (share.GuestAccess != SmbGuestAccessEnum.None && !_Settings.Smb.AllowGuest)
                warnings.Add("Guests cannot connect to '" + share.Name + "' while Smb.AllowGuest is false. The setting is saved and applies once Smb.AllowGuest is true.");
            if (share.GuestAccess != SmbGuestAccessEnum.None && share.Encryption == SmbEncryptionEnum.Required)
                warnings.Add("Guest sessions cannot encrypt, so Encryption Required keeps guests out of '" + share.Name + "'.");
            if (share.Accounts != null && _Settings.Smb.AllowGuest && share.GuestAccess != SmbGuestAccessEnum.None && share.Encryption != SmbEncryptionEnum.Required)
                warnings.Add("Accounts does not keep guests out: any user name without an account connects as a guest (GuestAccess " + share.GuestAccess + "). Set GuestAccess to None to admit only the listed accounts.");
            foreach (string network in share.ClientNetworks)
            {
                if (network == "0.0.0.0/0" || network == "::/0")
                    warnings.Add("ClientNetworks includes " + network + ", which lets any address connect.");
            }
            if (_Db.DatabaseType == DatabaseTypeEnum.Memory)
                warnings.Add("This controller runs in Memory mode, so the share and its files are lost when it restarts.");
            return warnings.Count > 0 ? warnings : null;
        }

        private static PepperXException NotFound(string id)
        {
            return new PepperXException(ApiErrorEnum.NotFound, 404, "SMB share '" + id + "' does not exist.");
        }

        private static FileSystemException Field(string message, string field)
        {
            return new FileSystemException(ApiErrorEnum.BadRequest, 400, message, new Dictionary<string, object> { { "Field", field } });
        }

        #endregion
    }
}
