namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;

    /// <summary>
    /// NFS export management (FILE_PROTOCOLS_PLAN.md FP7.2, design/files/DX.md "NFS exports"): validation, storage, the
    /// list, and the cached set the NFS frontend serves. Exports live in the metadata database, so every controller of a
    /// cluster serves the same set; a controller sees another controller's change within <see cref="RefreshInterval"/>.
    /// </summary>
    public sealed class NfsExportService
    {
        #region Public-Members

        /// <summary>
        /// Longest export name.
        /// </summary>
        public const int MaxNameLength = 64;

        /// <summary>
        /// Most client networks on one export.
        /// </summary>
        public const int MaxClientNetworks = 64;

        /// <summary>
        /// How long the NFS frontend serves a cached export set before reading it again, so a change made on another
        /// controller reaches this one. A change made on this controller applies at once.
        /// </summary>
        public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Raised after an export is created, replaced, or deleted on this controller.
        /// </summary>
        public event EventHandler? Changed;

        /// <summary>
        /// Takes back the delegations of files in a container whose export changed or went, so that clients ask again whether they may
        /// read them. Null when there are none.
        /// </summary>
        public NfsCachingGrantHolder? Delegations { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly Regex _NamePattern = new Regex("^[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly TimeSpan _RefreshMargin = TimeSpan.FromSeconds(1);
        private const int _IPv4Bits = 32;
        private const int _IPv6Bits = 128;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly FileSystemApiService _Files;
        private readonly PepperXSettings _Settings;
        private readonly SemaphoreSlim _CacheGate = new SemaphoreSlim(1, 1);
        private List<NfsExport>? _Cache = null;
        private DateTime _CacheUtc = DateTime.MinValue;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata driver; must offer <see cref="IMetadataDatabaseDriver.NfsExports"/>.</param>
        /// <param name="files">Filesystem API, which resolves export folders.</param>
        /// <param name="settings">Settings.</param>
        public NfsExportService(IMetadataDatabaseDriver db, FileSystemApiService files, PepperXSettings settings)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Files = files ?? throw new ArgumentNullException(nameof(files));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// One page of exports, ordered by name.
        /// </summary>
        /// <param name="query">Filters and page, or null for the first 100.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public async Task<EnumerationResult<NfsExport>> EnumerateAsync(NfsExportQuery? query, CancellationToken token = default)
        {
            query ??= new NfsExportQuery();
            List<NfsExport> all = await Store.ReadAllAsync(token).ConfigureAwait(false);
            IEnumerable<NfsExport> filtered = all;
            Dictionary<string, Container?> containers = new Dictionary<string, Container?>(StringComparer.Ordinal);
            List<NfsExport> named = new List<NfsExport>();
            foreach (NfsExport export in filtered)
            {
                Container? container = await ContainerOfAsync(containers, export.ContainerId, token).ConfigureAwait(false);
                if (container == null) continue;
                export.ContainerName = container.Name;
                named.Add(export);
            }
            IEnumerable<NfsExport> matching = named;
            if (!String.IsNullOrEmpty(query.ContainerName)) matching = matching.Where(e => String.Equals(e.ContainerName, query.ContainerName, StringComparison.Ordinal));
            if (!String.IsNullOrEmpty(query.Prefix)) matching = matching.Where(e => e.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase));
            List<NfsExport> ordered = matching.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();

            EnumerationResult<NfsExport> result = new EnumerationResult<NfsExport> { MaxResults = query.MaxResults };
            result.TotalRecords = ordered.Count;
            IEnumerable<NfsExport> window = ordered;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                string after = DecodeToken(query.ContinuationToken);
                window = ordered.Where(e => String.Compare(e.Name, after, StringComparison.OrdinalIgnoreCase) > 0);
            }
            else if (query.Skip > 0)
            {
                window = ordered.Skip(query.Skip);
            }
            List<NfsExport> remaining = window.ToList();
            List<NfsExport> page = remaining.Take(query.MaxResults).ToList();
            foreach (NfsExport export in page)
            {
                Container container = containers[export.ContainerId]!;
                export.Path = await PathOfAsync(container, export.ObjectId, token).ConfigureAwait(false) ?? String.Empty;
            }
            result.Objects = page;
            result.RecordsRemaining = remaining.Count - page.Count;
            result.EndOfResults = result.RecordsRemaining == 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = EncodeToken(page[page.Count - 1].Name);
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <summary>
        /// One export by ID.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export.</returns>
        /// <exception cref="PepperXException">NotFound.</exception>
        public async Task<NfsExport> ReadAsync(string id, CancellationToken token = default)
        {
            NfsExport export = await Store.ReadAsync(RequireId(id), token).ConfigureAwait(false) ?? throw NotFound(id);
            Container container = await _Files.ContainerByIdAsync(export.ContainerId, token).ConfigureAwait(false) ?? throw NotFound(id);
            export.ContainerName = container.Name;
            export.Path = await PathOfAsync(container, export.ObjectId, token).ConfigureAwait(false) ?? String.Empty;
            return export;
        }

        /// <summary>
        /// Create an export.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export, with warnings.</returns>
        public async Task<NfsExport> CreateAsync(NfsExportRequest request, CancellationToken token = default)
        {
            NfsExport export = await ValidateAsync(request, null, token).ConfigureAwait(false);
            export.Id = IdGenerator.GenerateNfsExportId();
            export.CreatedUtc = DateTime.UtcNow;
            export.LastUpdateUtc = export.CreatedUtc;
            await RefuseNestedAsync(export, token).ConfigureAwait(false);
            if (!await Store.CreateAsync(export, token).ConfigureAwait(false)) throw NameTaken(export.Name);
            OnChanged();
            export.Warnings = WarningsOf(export);
            return export;
        }

        /// <summary>
        /// Replace an export.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export, with warnings.</returns>
        public async Task<NfsExport> UpdateAsync(string id, NfsExportRequest request, CancellationToken token = default)
        {
            NfsExport current = await Store.ReadAsync(RequireId(id), token).ConfigureAwait(false) ?? throw NotFound(id);
            NfsExport export = await ValidateAsync(request, current.Id, token).ConfigureAwait(false);
            export.Id = current.Id;
            export.CreatedUtc = current.CreatedUtc;
            export.LastClientAddress = current.LastClientAddress;
            export.LastClientUtc = current.LastClientUtc;
            export.LastUpdateUtc = DateTime.UtcNow;
            await RefuseNestedAsync(export, token).ConfigureAwait(false);
            try
            {
                if (!await Store.UpdateAsync(export, token).ConfigureAwait(false)) throw NameTaken(export.Name);
            }
            catch (KeyNotFoundException)
            {
                throw NotFound(id);
            }
            OnChanged();
            RecallDelegations(current.ContainerId);
            export.Warnings = WarningsOf(export);
            return export;
        }

        /// <summary>
        /// Delete an export. Clients that have it mounted get stale filehandles.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            NfsExport? current = await Store.ReadAsync(RequireId(id), token).ConfigureAwait(false);
            if (!await Store.DeleteAsync(id, token).ConfigureAwait(false)) throw NotFound(id);
            OnChanged();
            if (current != null) RecallDelegations(current.ContainerId);
        }

        /// <summary>
        /// The exports the NFS frontend serves, with container names filled in: a cached copy at most
        /// <see cref="RefreshInterval"/> old. Exports of containers that no longer exist are left out.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Exports, ordered by name; callers must not change them.</returns>
        public async Task<IReadOnlyList<NfsExport>> ServedAsync(CancellationToken token = default)
        {
            List<NfsExport>? cache = _Cache;
            if (cache != null && DateTime.UtcNow - _CacheUtc < RefreshInterval) return cache;
            await _CacheGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Cache != null && DateTime.UtcNow - _CacheUtc < RefreshInterval) return _Cache;
                List<NfsExport> all = await Store.ReadAllAsync(token).ConfigureAwait(false);
                Dictionary<string, Container?> containers = new Dictionary<string, Container?>(StringComparer.Ordinal);
                List<NfsExport> served = new List<NfsExport>();
                foreach (NfsExport export in all)
                {
                    Container? container = await ContainerOfAsync(containers, export.ContainerId, token).ConfigureAwait(false);
                    if (container == null) continue;
                    export.ContainerName = container.Name;
                    served.Add(export);
                }
                _Cache = served;
                _CacheUtc = DateTime.UtcNow;
                return served;
            }
            finally
            {
                _CacheGate.Release();
            }
        }

        /// <summary>
        /// Record the last client that mounted an export.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <param name="address">Client address.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task RecordClientAsync(string id, string address, CancellationToken token = default)
        {
            return Store.RecordClientAsync(id, address, DateTime.UtcNow, token);
        }

        /// <summary>
        /// Parse a client network: a CIDR range, or a bare address meaning one host.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="network">The network.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseNetwork(string? text, out IPNetwork network)
        {
            network = default;
            if (String.IsNullOrWhiteSpace(text)) return false;
            string trimmed = text.Trim();
            if (trimmed.IndexOf('/') < 0)
            {
                if (!IPAddress.TryParse(trimmed, out IPAddress? address)) return false;
                network = new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? _IPv4Bits : _IPv6Bits);
                return true;
            }
            return IPNetwork.TryParse(trimmed, out network);
        }

        /// <summary>
        /// Whether an address is in any of an export's client networks. IPv4 addresses mapped into IPv6 match IPv4 ranges.
        /// </summary>
        /// <param name="export">Export.</param>
        /// <param name="address">Client address.</param>
        /// <returns>True when allowed.</returns>
        public static bool Allows(NfsExport export, IPAddress? address)
        {
            if (export == null || address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            foreach (string text in export.ClientNetworks)
            {
                if (TryParseNetwork(text, out IPNetwork network) && network.Contains(address)) return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private INfsExportMethods Store
        {
            get
            {
                return _Db.NfsExports ?? throw new NotSupportedInModeException(_Settings.GetMode(), "This node stores no NFS exports.");
            }
        }

        private void OnChanged()
        {
            _Cache = null;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        // In the background, now and once more when every controller has read the exports again: until then one may give out another.
        private void RecallDelegations(string containerId)
        {
            NfsCachingGrantHolder? delegations = Delegations;
            if (delegations == null) return;
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(async () =>
                {
                    await delegations.RecallContainerAsync(containerId, CancellationToken.None).ConfigureAwait(false);
                    await Task.Delay(RefreshInterval + _RefreshMargin).ConfigureAwait(false);
                    await delegations.RecallContainerAsync(containerId, CancellationToken.None).ConfigureAwait(false);
                });
            }
        }

        private async Task<NfsExport> ValidateAsync(NfsExportRequest request, string? id, CancellationToken token)
        {
            if (request == null) throw Field("Body", "The request body is required.");
            string name = (request.Name ?? String.Empty).Trim();
            if (name.Length == 0) throw Field("Name", "Name is required.");
            if (name.Length > MaxNameLength) throw Field("Name", "Name is " + name.Length + " characters; the most is " + MaxNameLength + ".");
            if (!_NamePattern.IsMatch(name) || name.Split('/').Any(part => part == "." || part == ".."))
                throw Field("Name", "Name '" + name + "' may hold only letters, digits, '.', '_', and '-', with single '/' between parts; clients mount host:/" + name + ".");
            if (String.IsNullOrWhiteSpace(request.ContainerName)) throw Field("ContainerName", "ContainerName is required.");
            Container container = await _Db.Containers.ReadByNameAsync(request.ContainerName, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException(request.ContainerName);

            if (request.ClientNetworks == null || request.ClientNetworks.Count == 0)
                throw Field("ClientNetworks", "ClientNetworks needs at least one CIDR range, such as 10.0.4.0/24.");
            if (request.ClientNetworks.Count > MaxClientNetworks)
                throw Field("ClientNetworks", "ClientNetworks has " + request.ClientNetworks.Count + " ranges; the most is " + MaxClientNetworks + ".");
            List<string> networks = new List<string>();
            foreach (string text in request.ClientNetworks)
            {
                if (!TryParseNetwork(text, out IPNetwork network))
                    throw Field("ClientNetworks", "'" + text + "' is not a CIDR range or an address. Use a range such as 10.0.4.0/24 (the address part must have no bits past the prefix) or one address.");
                string canonical = network.ToString();
                if (!networks.Contains(canonical, StringComparer.OrdinalIgnoreCase)) networks.Add(canonical);
            }
            if (request.AnonymousUid < 0 || request.AnonymousUid > FilesSettings.MaxPosixId)
                throw Field("AnonymousUid", "AnonymousUid must be 0 to " + FilesSettings.MaxPosixId.ToString(CultureInfo.InvariantCulture) + ".");
            if (request.AnonymousGid < 0 || request.AnonymousGid > FilesSettings.MaxPosixId)
                throw Field("AnonymousGid", "AnonymousGid must be 0 to " + FilesSettings.MaxPosixId.ToString(CultureInfo.InvariantCulture) + ".");
            if (request.RequireTls && !_Settings.Nfs.Tls.Configured)
                throw new FileSystemException(ApiErrorEnum.Conflict, 409, "RequireTls needs a TLS certificate on the controller. Set Nfs.Tls.PemCertificateFile and Nfs.Tls.PemPrivateKeyFile, or set RequireTls to false.", Context("Field", "RequireTls"));

            string path = (request.Path ?? String.Empty).Trim('/');
            long objectId = 0;
            if (path.Length > 0)
            {
                FileResolution resolution = await _Files.ResolveAsync(container.Name, path, false, token).ConfigureAwait(false);
                if (resolution.Object.Kind != FileKindEnum.Directory)
                    throw new FileSystemException(ApiErrorEnum.NotADirectory, 409, "'" + path + "' in container '" + container.Name + "' is not a folder; an export is a folder.", Context("Field", "Path"));
                objectId = resolution.Object.ObjectId == container.RootObjectId ? 0 : resolution.Object.ObjectId;
                path = resolution.Path;
            }

            return new NfsExport
            {
                Id = id ?? String.Empty,
                Name = name,
                ContainerName = container.Name,
                ContainerId = container.Id,
                ObjectId = objectId,
                Path = path,
                ClientNetworks = networks,
                ReadOnly = request.ReadOnly,
                Squash = request.Squash,
                AnonymousUid = request.AnonymousUid,
                AnonymousGid = request.AnonymousGid,
                RequireTls = request.RequireTls
            };
        }

        // NFSv4 clients reach every export below one root, so one export name cannot be a folder of another's.
        private async Task RefuseNestedAsync(NfsExport export, CancellationToken token)
        {
            List<NfsExport> all = await Store.ReadAllAsync(token).ConfigureAwait(false);
            foreach (NfsExport other in all)
            {
                if (String.Equals(other.Id, export.Id, StringComparison.Ordinal)) continue;
                if (String.Equals(other.Name, export.Name, StringComparison.OrdinalIgnoreCase)) throw NameTaken(export.Name);
                if (other.Name.StartsWith(export.Name + "/", StringComparison.OrdinalIgnoreCase) || export.Name.StartsWith(other.Name + "/", StringComparison.OrdinalIgnoreCase))
                    throw new FileSystemException(ApiErrorEnum.Conflict, 409, "Export '" + export.Name + "' and export '" + other.Name + "' would nest: one name cannot be a folder of another. Choose another name.", Context("Field", "Name"));
            }
        }

        private List<string> WarningsOf(NfsExport export)
        {
            List<string> warnings = new List<string>();
            if (!_Settings.Nfs.Enabled)
                warnings.Add("NFS is off on this controller (Nfs.Enabled is false). The export is saved; clients can mount it after Nfs.Enabled is set to true and the controller restarts.");
            foreach (string text in export.ClientNetworks)
            {
                if (!TryParseNetwork(text, out IPNetwork network) || network.PrefixLength != 0) continue;
                string family = network.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? "IPv4" : "IPv6";
                warnings.Add("Any " + family + " address can mount export '" + export.Name + "'. Use this only on a network you control.");
            }
            if (export.Squash == NfsSquashEnum.None)
                warnings.Add("Squash is None: root on a client in these networks acts as root in export '" + export.Name + "'.");
            return warnings;
        }

        private async Task<Container?> ContainerOfAsync(Dictionary<string, Container?> cache, string containerId, CancellationToken token)
        {
            if (cache.TryGetValue(containerId, out Container? known)) return known;
            Container? container = await _Files.ContainerByIdAsync(containerId, token).ConfigureAwait(false);
            cache[containerId] = container;
            return container;
        }

        private Task<string?> PathOfAsync(Container container, long objectId, CancellationToken token)
        {
            return _Files.PathOfObjectAsync(container, objectId, token);
        }

        private static string RequireId(string id)
        {
            if (String.IsNullOrWhiteSpace(id)) throw Field("Id", "The export ID is required.");
            return id;
        }

        private static string EncodeToken(string name)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(name));
        }

        private static string DecodeToken(string token)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(token));
            }
            catch (FormatException)
            {
                throw Field("ContinuationToken", "ContinuationToken is not one this list returned.");
            }
        }

        private static Dictionary<string, object> Context(string key, object value)
        {
            return new Dictionary<string, object> { { key, value } };
        }

        private static FileSystemException Field(string field, string message)
        {
            return new FileSystemException(ApiErrorEnum.BadRequest, 400, message, Context("Field", field));
        }

        private static PepperXException NotFound(string id)
        {
            return new FileSystemException(ApiErrorEnum.NotFound, 404, "No NFS export has ID '" + id + "'.", Context("Id", id));
        }

        private static PepperXException NameTaken(string name)
        {
            return new FileSystemException(ApiErrorEnum.Conflict, 409, "An NFS export named '" + name + "' already exists (names are compared ignoring case). Choose another name.", Context("Field", "Name"));
        }

        #endregion
    }
}
