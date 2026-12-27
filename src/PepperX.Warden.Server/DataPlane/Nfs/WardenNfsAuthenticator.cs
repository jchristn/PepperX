namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Net;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using SyslogLogging;

    /// <summary>
    /// Authenticates NFS calls through Warden (FP9.1, FP9.2, FP9.2a; F7). A call is from the credential its TLS client
    /// certificate is registered on, or, over RPCSEC_GSS, from the user its Kerberos principal maps to in the tenant that
    /// registered the realm of its ticket. AUTH_SYS ids are never an identity. The tenant's file-protocol settings then decide: NFS must be on, the
    /// method allowed, a required method used (both required: Kerberos inside a TLS connection whose certificate is
    /// registered in the same tenant), and the Kerberos flavor at least the tenant's minimum. Results are cached per presented
    /// identity until <see cref="CacheTtl"/> passes or any authorization change is seen, so one refusal is audited once per
    /// period rather than once per retried call. Thread-safe.
    /// </summary>
    public sealed class WardenNfsAuthenticator
    {
        /// <summary>
        /// How long an authentication is reused.
        /// </summary>
        public static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Most identities cached; past it the cache starts over.
        /// </summary>
        public const int MaxCachedIdentities = 65536;

        /// <summary>
        /// Message of the refusal of a call that presents no identity Warden accepts.
        /// </summary>
        public const string NoIdentityMessage = "AUTH_SYS alone is not accepted through Warden; mount over RPC-with-TLS with a client certificate registered on a credential, or with Kerberos (sec=krb5, krb5i, or krb5p).";

        private const string _Header = "[WardenNfs] ";
        private readonly DatabaseDriverBase _Database;
        private readonly AuthenticationService _Authentication;
        private readonly FileProtocolService _Protocols;
        private readonly PosixIdService _Posix;
        private readonly KerberosRealmService? _Kerberos;
        private readonly AuditService? _Audit;
        private readonly Func<bool> _RequireTls;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, WardenNfsPrincipalEntry> _Cache = new ConcurrentDictionary<string, WardenNfsPrincipalEntry>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="authentication">Authentication service.</param>
        /// <param name="protocols">Tenant file-protocol settings.</param>
        /// <param name="posix">POSIX id allocation.</param>
        /// <param name="kerberos">Kerberos realm registrations, or null when Kerberos is not served.</param>
        /// <param name="audit">Audit, or null.</param>
        /// <param name="monitor">Authorization change monitor; every change empties the cache. Null: entries expire only.</param>
        /// <param name="requireTls">Whether Warden's listener refuses calls outside TLS (<c>DataPlane.Nfs.RequireTls</c>).</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WardenNfsAuthenticator(DatabaseDriverBase database, AuthenticationService authentication, FileProtocolService protocols, PosixIdService posix, KerberosRealmService? kerberos, AuditService? audit, AuthzVersionMonitor? monitor, Func<bool> requireTls, LoggingModule? logging)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            _Protocols = protocols ?? throw new ArgumentNullException(nameof(protocols));
            _Posix = posix ?? throw new ArgumentNullException(nameof(posix));
            _RequireTls = requireTls ?? throw new ArgumentNullException(nameof(requireTls));
            _Kerberos = kerberos;
            _Audit = audit;
            _Logging = logging;
            if (monitor != null) monitor.Changed += (sender, args) => _Cache.Clear();
        }

        /// <summary>
        /// Authenticate a call.
        /// </summary>
        /// <param name="caller">The call's context from OpenNFS.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The principal. Never null.</returns>
        /// <exception cref="UnauthorizedAccessException">The call presents no accepted identity, or its tenant refuses it.</exception>
        public async Task<WardenNfsPrincipal> AuthenticateAsync(NfsCallerContext? caller, CancellationToken token)
        {
            if (caller == null) throw new UnauthorizedAccessException(NoIdentityMessage);
            string? thumbprint = caller.ClientCertificate != null ? ClientCertificateService.Thumbprint(caller.ClientCertificate) : null;
            bool gss = caller.AuthFlavor == NfsAuthFlavor.RpcSecGss && !String.IsNullOrEmpty(caller.GssPrincipal);
            string key = gss ? KerberosKey(caller, thumbprint) : thumbprint != null ? "c:" + thumbprint : "a:" + (ClientOf(caller)?.ToString() ?? "unknown");
            long now = Environment.TickCount64;
            WardenNfsPrincipalEntry? cached;
            if (!_Cache.TryGetValue(key, out cached) || cached.ExpiresMs <= now)
            {
                cached = await AuthenticateUncachedAsync(caller, key, thumbprint, gss, token).ConfigureAwait(false);
                if (_Cache.Count >= MaxCachedIdentities) _Cache.Clear();
                _Cache[key] = cached;
            }

            if (cached.Principal == null) throw new UnauthorizedAccessException(cached.Refusal ?? NoIdentityMessage);
            return cached.Principal;
        }

        /// <summary>
        /// A request context for one operation of a principal, for authorization and audit.
        /// </summary>
        /// <param name="principal">Principal.</param>
        /// <param name="caller">The call's context, or null.</param>
        /// <param name="operation">Operation name.</param>
        /// <param name="container">Container name the operation is on, or null.</param>
        /// <returns>The context. Never null.</returns>
        public RequestContext ContextFor(WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, string? container)
        {
            ArgumentNullException.ThrowIfNull(principal);
            RequestContext context = NewContext(caller, operation, container);
            context.TenantId = principal.TenantId;
            context.Authentication = principal.Authentication;
            return context;
        }

        /// <summary>
        /// Forget every cached authentication.
        /// </summary>
        public void Clear()
        {
            _Cache.Clear();
        }

        private async Task<WardenNfsPrincipalEntry> AuthenticateUncachedAsync(NfsCallerContext caller, string key, string? thumbprint, bool gss, CancellationToken token)
        {
            long expires = Environment.TickCount64 + (long)CacheTtl.TotalMilliseconds;
            RequestContext context = NewContext(caller, "AUTHENTICATE", null);
            if (_RequireTls() && caller.Transport != NfsTransportKind.Tls)
            {
                return Refuse(context, key, "this Warden accepts NFS only over RPC-with-TLS", expires, true);
            }

            if (!gss && thumbprint == null) return Refuse(context, key, NoIdentityMessage, expires, true);

            AuthenticationOutcome outcome;
            NfsAuthMethodEnum method;
            KerberosFlavorEnum flavor = KerberosFlavorEnum.Krb5;
            if (gss)
            {
                method = NfsAuthMethodEnum.Kerberos;
                flavor = FlavorOf(caller.GssService);
                if (_Kerberos == null) return Refuse(context, key, "Kerberos is not served by this Warden", expires, true);
                string service = caller.GssServicePrincipal ?? String.Empty;
                KerberosResolution resolution = await _Kerberos.ResolveTicketAsync(caller.GssRealm ?? String.Empty, caller.GssPrincipalName ?? String.Empty, service.Substring(service.LastIndexOf('@') + 1), token).ConfigureAwait(false);
                outcome = await _Authentication.AuthenticateKerberosAsync(caller.GssPrincipal, resolution, context, token).ConfigureAwait(false);
            }
            else
            {
                method = NfsAuthMethodEnum.Tls;
                outcome = await _Authentication.AuthenticateClientCertificateAsync(thumbprint, context, token).ConfigureAwait(false);
            }

            if (!outcome.Continue || context.TenantId == null) return new WardenNfsPrincipalEntry(null, "Authentication failed.", expires);

            string tenantId = context.TenantId;
            NfsTenantSettings settings = await _Protocols.NfsInForceAsync(tenantId, token).ConfigureAwait(false);
            string? policy = await PolicyRefusalAsync(settings, method, flavor, caller, thumbprint, tenantId, token).ConfigureAwait(false);
            if (policy != null) return Refuse(context, key, policy, expires, false);

            AuthenticationContext auth = context.Authentication;
            PosixIdentity ids;
            if (auth.PrincipalType == PrincipalTypeEnum.Credential && auth.Credential != null)
            {
                ids = auth.Credential.PosixUid.HasValue && auth.Credential.PosixGid.HasValue
                    ? new PosixIdentity(auth.Credential.PosixUid.Value, auth.Credential.PosixGid.Value)
                    : await _Posix.EnsureCredentialAsync(tenantId, auth.Credential.Id, token).ConfigureAwait(false);
            }
            else if (auth.User != null)
            {
                ids = auth.User.PosixUid.HasValue && auth.User.PosixGid.HasValue
                    ? new PosixIdentity(auth.User.PosixUid.Value, auth.User.PosixGid.Value)
                    : await _Posix.EnsureUserAsync(tenantId, auth.User.Id, token).ConfigureAwait(false);
            }
            else
            {
                return Refuse(context, key, "the principal is neither a credential nor a user", expires, false);
            }

            WardenNfsPrincipal principal = new WardenNfsPrincipal(key, tenantId, auth, method, ids.Uid, ids.Gid);
            _Logging?.Debug(_Header + "authenticated " + principal.Display + " of tenant " + tenantId + " by " + method + " from " + (context.SourceIp ?? "unknown"));
            return new WardenNfsPrincipalEntry(principal, null, expires);
        }

        // A cached identity is one client of one realm's ticket. The realm's owner chooses the names, so their lengths are in the key: no
        // name can be made to look like another one.
        private static string KerberosKey(NfsCallerContext caller, string? thumbprint)
        {
            string service = caller.GssServicePrincipal ?? String.Empty;
            string realm = caller.GssRealm ?? String.Empty;
            return "k:" + (caller.GssService?.ToString() ?? "none") + "|" + (thumbprint ?? "-") + "|" + service.Length + ":" + service + "|" + realm.Length + ":" + realm + "|" + (caller.GssPrincipalName ?? String.Empty);
        }

        // Why the tenant refuses a method, or null when it accepts it.
        private async Task<string?> PolicyRefusalAsync(NfsTenantSettings settings, NfsAuthMethodEnum method, KerberosFlavorEnum flavor, NfsCallerContext caller, string? thumbprint, string tenantId, CancellationToken token)
        {
            if (!settings.Enabled) return "the tenant does not offer NFS";
            if (method == NfsAuthMethodEnum.Tls)
            {
                if (!settings.Accepts(NfsAuthMethodEnum.Tls)) return "the tenant does not accept TLS client certificates for NFS";
                if (settings.Kerberos == FileAuthModeEnum.Required) return "the tenant requires Kerberos for NFS";
                return null;
            }

            if (!settings.Accepts(NfsAuthMethodEnum.Kerberos)) return "the tenant does not accept Kerberos for NFS";
            if (flavor < settings.KerberosMinimumFlavor) return "the tenant requires at least " + settings.KerberosMinimumFlavor.ToString().ToLowerInvariant() + " for NFS";
            if (settings.Tls != FileAuthModeEnum.Required) return null;
            if (caller.Transport != NfsTransportKind.Tls || thumbprint == null) return "the tenant requires Kerberos inside a TLS connection with a registered client certificate";
            ClientCertificate? registered = await _Database.ClientCertificates.ReadByThumbprintAsync(thumbprint, token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            if (registered == null || !registered.Active || now < registered.NotBeforeUtc || now > registered.NotAfterUtc || !String.Equals(registered.TenantId, tenantId, StringComparison.Ordinal))
                return "the connection's client certificate is not registered in the tenant";
            return null;
        }

        private WardenNfsPrincipalEntry Refuse(RequestContext context, string key, string reason, long expires, bool audit)
        {
            if (audit || context.TenantId != null) _Audit?.Post(AuditEventTypeEnum.AuthFailure, context, "NFS: " + reason, 403);
            _Logging?.Info(_Header + "refused NFS from " + (context.SourceIp ?? "unknown") + " (" + key.Substring(0, Math.Min(key.Length, 80)) + "): " + reason);
            return new WardenNfsPrincipalEntry(null, reason, expires);
        }

        private RequestContext NewContext(NfsCallerContext? caller, string operation, string? container)
        {
            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.Nfs;
            context.Method = operation;
            context.RawUrl = "/nfs" + (container != null ? "/" + container : String.Empty);
            context.SourceIp = AddressOf(caller);
            context.UserAgent = caller != null ? "nfs/" + caller.ProtocolVersion + (caller.ProtocolVersion == 4 ? "." + caller.MinorVersion : String.Empty) : null;
            return context;
        }

        /// <summary>
        /// The client's address, behind a relay too, or null.
        /// </summary>
        internal string? AddressOf(NfsCallerContext? caller)
        {
            return ClientOf(caller)?.ToString();
        }

        /// <summary>
        /// The address of a caller, behind a proxy too.
        /// </summary>
        /// <param name="caller">Caller, or null.</param>
        /// <returns>The address, or null.</returns>
        public IPAddress? ClientOf(NfsCallerContext? caller)
        {
            IPAddress? address = caller?.RemoteEndPoint?.Address;
            if (address != null && address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return address;
        }

        private static KerberosFlavorEnum FlavorOf(NfsGssServiceLevel? service)
        {
            if (service == NfsGssServiceLevel.Privacy) return KerberosFlavorEnum.Krb5p;
            if (service == NfsGssServiceLevel.Integrity) return KerberosFlavorEnum.Krb5i;
            return KerberosFlavorEnum.Krb5;
        }
    }
}
