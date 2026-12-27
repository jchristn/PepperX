namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Tenant file-protocol settings (archive/FILE_PROTOCOLS_PLAN.md F7, F8, FP9.2b, FP10.2c): reads them with the system's limits, applies a
    /// tenant administrator's change after checking it against those limits, and answers the data planes with the settings
    /// in force. In-force settings are cached per tenant and dropped when the tenant's authorization version moves (every
    /// write publishes it), so every replica follows a change within one version poll. Thread-safe.
    /// </summary>
    public class FileProtocolService
    {
        private readonly DatabaseDriverBase _Database;
        private readonly Func<FileProtocolLimits> _Limits;
        private readonly ConcurrentDictionary<string, TenantFileProtocols> _Cache = new ConcurrentDictionary<string, TenantFileProtocols>(StringComparer.Ordinal);

        // Moves with every invalidation, so a read that raced one does not put back what it read before.
        private int _Epoch = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Database.</param>
        /// <param name="limits">Returns the system's current limits; read on every use, so settings changes apply live.</param>
        /// <param name="monitor">Authorization version monitor whose changes drop cached settings, or null (no caching
        /// across replicas is then safe only for a single replica).</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> or <paramref name="limits"/> is null.</exception>
        public FileProtocolService(DatabaseDriverBase database, Func<FileProtocolLimits> limits, AuthzVersionMonitor? monitor = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Limits = limits ?? throw new ArgumentNullException(nameof(limits));
            if (monitor != null) monitor.Changed += OnChanged;
        }

        /// <summary>
        /// The system's current limits.
        /// </summary>
        public FileProtocolLimits Limits
        {
            get
            {
                return _Limits();
            }
        }

        /// <summary>
        /// A tenant's saved settings with the system's limits, for the management API.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings; defaults (everything off) when the tenant saved none.</returns>
        /// <exception cref="IdentityRuleException">The tenant does not exist.</exception>
        public async Task<TenantFileProtocols> ReadAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            await RequireTenantAsync(tenantId, token).ConfigureAwait(false);
            TenantFileProtocols settings = await _Database.TenantFileProtocols.ReadAsync(tenantId, token).ConfigureAwait(false) ?? TenantFileProtocols.Defaults(tenantId);
            settings.System = _Limits();
            return settings;
        }

        /// <summary>
        /// What anyone of the tenant needs to connect: the settings in force, and where clients connect to (FP29.4).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer. Never null.</returns>
        /// <exception cref="IdentityRuleException">The tenant does not exist.</exception>
        public async Task<FileProtocolsConnect> ConnectAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            await RequireTenantAsync(tenantId, token).ConfigureAwait(false);
            FileProtocolLimits limits = _Limits();
            NfsTenantSettings nfs = await NfsInForceAsync(tenantId, token).ConfigureAwait(false);
            SmbTenantSettings smb = await SmbInForceAsync(tenantId, token).ConfigureAwait(false);
            return new FileProtocolsConnect
            {
                TenantId = tenantId,
                Nfs = new NfsConnect
                {
                    Enabled = nfs.Enabled,
                    Listening = limits.NfsListening,
                    Tls = nfs.Tls,
                    Kerberos = nfs.Kerberos,
                    KerberosFlavors = nfs.KerberosFlavors,
                    Hostnames = limits.NfsHostnames,
                    Port = limits.NfsPort
                },
                Smb = new SmbConnect
                {
                    Enabled = smb.Enabled,
                    Listening = limits.SmbListening,
                    AccessKey = smb.AccessKey,
                    Password = smb.Password,
                    Kerberos = smb.Kerberos,
                    Encryption = smb.Encryption,
                    Hostnames = limits.SmbHostnames,
                    Port = limits.SmbPort,
                    MinDialect = limits.SmbMinDialect
                }
            };
        }

        /// <summary>
        /// Apply a change. Fields left out keep their values. A method the system does not allow cannot be turned on, and
        /// neither NFS nor SMB can be enabled without a method.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="request">Change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored settings with the system's limits.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="IdentityRuleException">The tenant does not exist, or the change breaks a rule.</exception>
        public async Task<TenantFileProtocols> UpdateAsync(string tenantId, TenantFileProtocolsRequest request, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentNullException.ThrowIfNull(request);
            await RequireTenantAsync(tenantId, token).ConfigureAwait(false);
            TenantFileProtocols? stored = await _Database.TenantFileProtocols.ReadAsync(tenantId, token).ConfigureAwait(false);
            TenantFileProtocols next = stored ?? TenantFileProtocols.Defaults(tenantId);
            FileProtocolLimits limits = _Limits();
            if (request.Nfs != null)
            {
                NfsTenantSettingsRequest n = request.Nfs;
                NfsTenantSettings before = next.Nfs.Clone();
                if (n.Tls != null) next.Nfs.Tls = CheckMode(n.Tls.Value, nameof(n.Tls));
                if (n.Kerberos != null) next.Nfs.Kerberos = CheckMode(n.Kerberos.Value, nameof(n.Kerberos));
                if (n.KerberosMinimumFlavor != null)
                {
                    if (!Enum.IsDefined(n.KerberosMinimumFlavor.Value)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "kerberosMinimumFlavor must be Krb5, Krb5i, or Krb5p.");
                    next.Nfs.KerberosMinimumFlavor = n.KerberosMinimumFlavor.Value;
                }

                if (n.Enabled != null) next.Nfs.Enabled = n.Enabled.Value;
                if (next.Nfs.Tls != FileAuthModeEnum.Off && before.Tls == FileAuthModeEnum.Off && !limits.AllowedNfsMethods.Contains(NfsAuthMethodEnum.Tls))
                {
                    throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The system administrator does not allow client certificates (Tls) for NFS (Files.AllowedNfsMethods).");
                }

                if (next.Nfs.Kerberos != FileAuthModeEnum.Off && before.Kerberos == FileAuthModeEnum.Off && !limits.AllowedNfsMethods.Contains(NfsAuthMethodEnum.Kerberos))
                {
                    throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The system administrator does not allow Kerberos for NFS (Files.AllowedNfsMethods).");
                }

                if (next.Nfs.Enabled && next.Nfs.Tls == FileAuthModeEnum.Off && next.Nfs.Kerberos == FileAuthModeEnum.Off)
                {
                    throw new IdentityRuleException(IdentityRuleEnum.Invalid, "NFS needs an authentication method: allow or require Tls (client certificates) or Kerberos. AUTH_SYS alone is never accepted.");
                }
            }

            if (request.Smb != null) ApplySmb(next.Smb, request.Smb, limits);
            TenantFileProtocols saved = await _Database.TenantFileProtocols.WriteAsync(next, token).ConfigureAwait(false);
            Invalidate(tenantId);
            saved.System = limits;
            return saved;
        }

        /// <summary>
        /// The NFS settings in force for a tenant: the saved settings with every method the system no longer allows turned
        /// off, and NFS off when no method remains. For the data plane; cached until <see cref="Invalidate"/>.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings. Never null.</returns>
        public async Task<NfsTenantSettings> NfsInForceAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            TenantFileProtocols settings = await CachedAsync(tenantId, token).ConfigureAwait(false);
            return InForce(settings.Nfs, _Limits());
        }

        /// <summary>
        /// The SMB settings in force for a tenant, as <see cref="NfsInForceAsync"/> answers for NFS.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings. Never null.</returns>
        public async Task<SmbTenantSettings> SmbInForceAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            TenantFileProtocols settings = await CachedAsync(tenantId, token).ConfigureAwait(false);
            return InForce(settings.Smb, _Limits());
        }

        /// <summary>
        /// Drop the cached settings of one tenant, or of every tenant.
        /// </summary>
        /// <param name="tenantId">Tenant, or null for all.</param>
        public void Invalidate(string? tenantId)
        {
            Interlocked.Increment(ref _Epoch);
            if (String.IsNullOrEmpty(tenantId)) _Cache.Clear();
            else _Cache.TryRemove(tenantId, out _);
        }

        /// <summary>
        /// Apply the system's limits to saved settings.
        /// </summary>
        /// <param name="saved">Saved settings.</param>
        /// <param name="limits">Limits.</param>
        /// <returns>A copy in force.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static NfsTenantSettings InForce(NfsTenantSettings saved, FileProtocolLimits limits)
        {
            ArgumentNullException.ThrowIfNull(saved);
            ArgumentNullException.ThrowIfNull(limits);
            NfsTenantSettings copy = saved.Clone();
            if (!limits.AllowedNfsMethods.Contains(NfsAuthMethodEnum.Tls)) copy.Tls = FileAuthModeEnum.Off;
            if (!limits.AllowedNfsMethods.Contains(NfsAuthMethodEnum.Kerberos)) copy.Kerberos = FileAuthModeEnum.Off;
            if (copy.Tls == FileAuthModeEnum.Off && copy.Kerberos == FileAuthModeEnum.Off) copy.Enabled = false;
            return copy;
        }

        /// <summary>
        /// Apply the system's limits to saved SMB settings: a method the system does not allow, and Kerberos while Warden
        /// cannot accept it, is off, and SMB is off when no method remains.
        /// </summary>
        /// <param name="saved">Saved settings.</param>
        /// <param name="limits">Limits.</param>
        /// <returns>A copy in force.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SmbTenantSettings InForce(SmbTenantSettings saved, FileProtocolLimits limits)
        {
            ArgumentNullException.ThrowIfNull(saved);
            ArgumentNullException.ThrowIfNull(limits);
            SmbTenantSettings copy = saved.Clone();
            if (!limits.AllowedSmbMethods.Contains(SmbAuthMethodEnum.AccessKey)) copy.AccessKey = false;
            if (!limits.AllowedSmbMethods.Contains(SmbAuthMethodEnum.Password)) copy.Password = false;
            if (!limits.SmbKerberosAvailable || !limits.AllowedSmbMethods.Contains(SmbAuthMethodEnum.Kerberos)) copy.Kerberos = false;
            if (copy.Methods.Count == 0) copy.Enabled = false;
            return copy;
        }

        private static void ApplySmb(SmbTenantSettings next, SmbTenantSettingsRequest request, FileProtocolLimits limits)
        {
            SmbTenantSettings before = next.Clone();
            if (request.AccessKey != null) next.AccessKey = request.AccessKey.Value;
            if (request.Password != null) next.Password = request.Password.Value;
            if (request.Kerberos != null) next.Kerberos = request.Kerberos.Value;
            if (request.Encryption != null)
            {
                if (!Enum.IsDefined(request.Encryption.Value)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "encryption must be Off, Preferred, or Required.");
                next.Encryption = request.Encryption.Value;
            }

            if (request.Enabled != null) next.Enabled = request.Enabled.Value;
            if (next.Kerberos && !before.Kerberos && !limits.SmbKerberosAvailable)
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "This version of Warden cannot accept Kerberos over SMB yet. Use access keys or SMB passwords.");
            }

            foreach (SmbAuthMethodEnum method in next.Methods)
            {
                if (before.Methods.Contains(method) || limits.AllowedSmbMethods.Contains(method)) continue;
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The system administrator does not allow " + method + " for SMB (Files.AllowedSmbMethods).");
            }

            if (next.Enabled && next.Methods.Count == 0)
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "SMB needs a sign-in method: turn on accessKey, password, or kerberos. Guest and anonymous sessions are never accepted.");
            }
        }

        private async Task<TenantFileProtocols> CachedAsync(string tenantId, CancellationToken token)
        {
            TenantFileProtocols? settings;
            if (_Cache.TryGetValue(tenantId, out settings)) return settings;
            int epoch = Volatile.Read(ref _Epoch);
            settings = await _Database.TenantFileProtocols.ReadAsync(tenantId, token).ConfigureAwait(false) ?? TenantFileProtocols.Defaults(tenantId);
            if (epoch == Volatile.Read(ref _Epoch)) _Cache[tenantId] = settings;
            return settings;
        }

        private void OnChanged(object? sender, AuthzVersionChangedEventArgs args)
        {
            Interlocked.Increment(ref _Epoch);
            if (String.Equals(args.Scope, AuthzScopes.Global, StringComparison.Ordinal)) _Cache.Clear();
            else _Cache.TryRemove(args.Scope, out _);
        }

        private static FileAuthModeEnum CheckMode(FileAuthModeEnum mode, string field)
        {
            if (!Enum.IsDefined(mode)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, Char.ToLowerInvariant(field[0]) + field.Substring(1) + " must be Off, Allowed, or Required.");
            return mode;
        }

        private async Task RequireTenantAsync(string tenantId, CancellationToken token)
        {
            Tenant? tenant = await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false);
            if (tenant == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Tenant not found.");
        }
    }
}
