namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Rpc.Security.Kerberos;
    using OpenNFS.Rpc.Transport;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using SyslogLogging;

    /// <summary>
    /// Kerberos tickets of NFS clients (archive/FILE_PROTOCOLS_PLAN.md FP9.2a). OpenNFS checks a ticket with a key of the realm that issued it. A
    /// realm is registered by one tenant, so the ticket's realm names the tenant before anything is trusted, and only that tenant's
    /// keytab can open it. This decides who may start an RPCSEC_GSS context; <see cref="WardenNfsAuthenticator"/> decides again about
    /// every call made with it. Thread-safe.
    /// </summary>
    public sealed class WardenNfsKerberosAcceptor : IOpenNfsKerberosAcceptor
    {
        private const string _Header = "[WardenNfs] ";
        private const string _ServiceClass = "nfs";
        private const string _Reason = "): ";
        private const string _RefusedPrincipal = "The Kerberos acceptor refused the principal ";
        private const string _NoKey = " key is available for ";
        private const int _MaxRefusals = 4096;
        private const int _MaxText = 512;
        private readonly KerberosRealmService _Realms;
        private readonly FileProtocolService _Protocols;
        private readonly AuditService? _Audit;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, long> _Refusals = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="realms">Kerberos realms of tenants.</param>
        /// <param name="protocols">Tenant file-protocol settings.</param>
        /// <param name="audit">Audit, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WardenNfsKerberosAcceptor(KerberosRealmService realms, FileProtocolService protocols, AuditService? audit, LoggingModule? logging)
        {
            _Realms = realms ?? throw new ArgumentNullException(nameof(realms));
            _Protocols = protocols ?? throw new ArgumentNullException(nameof(protocols));
            _Audit = audit;
            _Logging = logging;
        }

        /// <inheritdoc />
        public async ValueTask<IReadOnlyList<KerberosKey>> GetServiceKeysAsync(OpenNfsKerberosKeyRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.ServiceName.Components.Count != 2 || !String.Equals(request.ServiceName.Components[0], _ServiceClass, StringComparison.OrdinalIgnoreCase))
            {
                // A keytab may hold keys of other services too; their tickets are not for this one.
                return Refuse(request, null, "service", "the ticket is for " + request.ServiceName + ", not for an nfs/ service");
            }

            KerberosRealm? realm = await _Realms.FindAsync(request.ServiceRealm, cancellationToken).ConfigureAwait(false);
            if (realm == null || !realm.Active) return Refuse(request, realm, "realm", "realm " + request.ServiceRealm + (realm == null ? " is not registered" : " is disabled"));
            NfsTenantSettings settings = await _Protocols.NfsInForceAsync(realm.TenantId, cancellationToken).ConfigureAwait(false);
            if (!settings.Enabled) return Refuse(request, realm, "off", "the tenant does not offer NFS");
            if (!settings.Accepts(NfsAuthMethodEnum.Kerberos)) return Refuse(request, realm, "method", "the tenant does not accept Kerberos for NFS");

            byte[]? keytab = _Realms.Keytab(realm);
            if (keytab == null) return Refuse(request, realm, "keytab", "the keytab of realm " + realm.Realm + " is missing or does not decrypt");
            IReadOnlyList<KerberosKey> keys = await new OpenNfsKerberosKeytabAcceptor(KerberosKeytab.Read(keytab)).GetServiceKeysAsync(request, cancellationToken).ConfigureAwait(false);
            return keys.Count > 0 ? keys : Refuse(request, realm, "keytab", "the keytab of realm " + realm.Realm + " has no key of " + request.ServiceName);
        }

        /// <inheritdoc />
        public async ValueTask<bool> AuthorizePrincipalAsync(OpenNfsKerberosPrincipalContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            KerberosResolution resolution = await _Realms.ResolveTicketAsync(context.ClientRealm, context.ClientName.ToString(), context.ServiceRealm, cancellationToken).ConfigureAwait(false);
            if (resolution.User != null && resolution.Refusal == null) return true;
            Refused(context.Connection, resolution.Realm?.TenantId, context.ClientPrincipal, "principal", resolution.Refusal ?? "principal maps to no user");
            return false;
        }

        /// <summary>
        /// OpenNFS refused a ticket: for a reason of its own, such as an expired one or one it saw before, or because of an answer above,
        /// which has been recorded.
        /// </summary>
        /// <param name="message">What OpenNFS says about it.</param>
        public void OnRefused(string message)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (message.Contains(_RefusedPrincipal, StringComparison.Ordinal) || message.Contains(_NoKey, StringComparison.Ordinal)) return;
            int at = message.IndexOf(_Reason, StringComparison.Ordinal);
            // The line names no client address, so what is recorded once is each kind of refusal: the status before the reason.
            Refused(null, null, null, at < 0 ? String.Empty : message.Substring(0, at), at < 0 ? message : message.Substring(at + _Reason.Length));
        }

        private IReadOnlyList<KerberosKey> Refuse(OpenNfsKerberosKeyRequest request, KerberosRealm? realm, string kind, string reason)
        {
            Refused(request.Connection, realm?.TenantId, null, kind, reason);
            return Array.Empty<KerberosKey>();
        }

        // A client that is refused asks again and again: one record per client, kind, and period, as for a refused call. Before a ticket is
        // checked its names are whatever the sender wrote, so they are no part of the kind.
        private void Refused(RpcConnectionInfo? connection, string? tenantId, string? principal, string kind, string reason)
        {
            IPAddress? address = connection?.RemoteEndPoint?.Address;
            if (address != null && address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            string key = address + "|" + tenantId + "|" + kind + "|" + principal;
            long now = Environment.TickCount64;
            if (_Refusals.TryGetValue(key, out long until) && until > now) return;
            if (_Refusals.Count >= _MaxRefusals) _Refusals.Clear();
            _Refusals[key] = now + (long)WardenNfsAuthenticator.CacheTtl.TotalMilliseconds;

            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.Nfs;
            context.Method = "AUTHENTICATE";
            context.RawUrl = "/nfs";
            context.SourceIp = address?.ToString();
            context.Authentication.Scheme = AuthSchemeEnum.Kerberos;
            context.Authentication.AttemptedIdentity = principal == null ? null : "principal " + Clean(principal);
            if (tenantId != null) context.Authentication.Failed = new FailedTarget { TenantId = tenantId };
            _Audit?.Post(AuditEventTypeEnum.AuthFailure, context, "NFS: " + Clean(reason), 401);
            _Logging?.Info(_Header + "refused a Kerberos ticket from " + (context.SourceIp ?? "a client") + ": " + Clean(reason));
        }

        private static string Clean(string text)
        {
            StringBuilder clean = new StringBuilder(Math.Min(text.Length, _MaxText));
            foreach (char c in text)
            {
                if (clean.Length == _MaxText) break;
                clean.Append(Char.IsControl(c) ? '?' : c);
            }

            return clean.ToString();
        }
    }
}
