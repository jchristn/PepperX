namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Security;
    using OpenCIFS.Server;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Kerberos sign-in (FILE_PROTOCOLS_PLAN.md FP10.2b). OpenCIFS checks the ticket, with a key of the realm that issued it. A realm is
    /// registered by one tenant, so the realm of the ticket names the tenant before anything is trusted. The client's principal must
    /// then map to a user of that same tenant: whoever holds a realm's keytab can make tickets that name anyone.
    /// </summary>
    internal sealed partial class WardenSmbConnection
    {
        private const string _KerberosFailure = "Kerberos session setup failed";
        private const string _KerberosReason = "): ";
        private const string _ServiceClass = "cifs";
        private const int _MaxReason = 512;

        /// <inheritdoc />
        public async ValueTask<IReadOnlyList<KerberosKey>> GetServiceKeysAsync(OpenCifsKerberosKeyRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            SmbSignIn signIn = new SmbSignIn(NewContext("SESSION_SETUP", null)) { Method = SmbAuthMethodEnum.Kerberos, ServiceRealm = request.ServiceRealm };
            signIn.Context.Authentication.Scheme = AuthSchemeEnum.Kerberos;
            IReadOnlyList<KerberosKey> keys = await ServiceKeysAsync(signIn, request, cancellationToken).ConfigureAwait(false);
            // Refused before the client is known: OpenCIFS says next that the sign-in failed, and this is why.
            if (signIn.Refusal != null) Expect(signIn);
            return keys;
        }

        /// <inheritdoc />
        public async ValueTask<OpenCifsKerberosPrincipalMapping?> MapPrincipalAsync(OpenCifsKerberosPrincipalContext context, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            RequestContext request = NewContext("SESSION_SETUP", null);
            int epoch = _Frontend.Epoch;
            KerberosResolution resolution = await ResolveAsync(context.ClientRealm, context.ClientName.ToString(), context.ServiceRealm, cancellationToken).ConfigureAwait(false);
            SmbSignIn signIn = await _Frontend.Authentication.BeginKerberosAsync(context.ClientPrincipal, context.ServiceRealm, resolution, request, cancellationToken).ConfigureAwait(false);
            Expect(signIn);
            if (signIn.Refusal != null || request.TenantId == null) return null;

            SmbTenantSettings settings = await _Frontend.Protocols.SmbInForceAsync(request.TenantId, cancellationToken).ConfigureAwait(false);
            signIn.Refusal = PolicyRefusal(settings, SmbAuthMethodEnum.Kerberos);
            if (signIn.Refusal == null && TenantId != null && !String.Equals(TenantId, request.TenantId, StringComparison.Ordinal)) signIn.Refusal = _OtherTenant;
            if (signIn.Refusal != null) return null;

            WardenSmbSession session = await ExpectAsync(signIn, request.TenantId, settings, epoch, cancellationToken).ConfigureAwait(false);
            // The user name is only for OpenCIFS's own messages, by which a sign-in is found again.
            return new OpenCifsKerberosPrincipalMapping(signIn.UserName, String.Empty, session.Key);
        }

        private void Expect(SmbSignIn signIn)
        {
            lock (_SignInLock) _Pending.Add(signIn);
        }

        private async Task<IReadOnlyList<KerberosKey>> ServiceKeysAsync(SmbSignIn signIn, OpenCifsKerberosKeyRequest request, CancellationToken token)
        {
            if (await _Frontend.Authentication.SmbLimitedAsync(signIn, token).ConfigureAwait(false)) return Array.Empty<KerberosKey>();
            if (request.ServiceName.Components.Count != 2 || !String.Equals(request.ServiceName.Components[0], _ServiceClass, StringComparison.OrdinalIgnoreCase))
            {
                // A keytab may hold keys of other services too; their tickets are not for this one.
                signIn.Refusal = "the ticket is for " + request.ServiceName + ", not for a cifs/ service";
                return Array.Empty<KerberosKey>();
            }

            KerberosRealm? realm = await _Frontend.Kerberos.FindAsync(request.ServiceRealm, token).ConfigureAwait(false);
            if (realm == null || !realm.Active)
            {
                signIn.Refusal = "realm " + request.ServiceRealm + (realm == null ? " is not registered" : " is disabled");
                if (realm != null) signIn.Context.Authentication.Failed = new FailedTarget { TenantId = realm.TenantId };
                return Array.Empty<KerberosKey>();
            }

            signIn.Context.Authentication.Failed = new FailedTarget { TenantId = realm.TenantId };
            if (TenantId != null && !String.Equals(TenantId, realm.TenantId, StringComparison.Ordinal)) signIn.Refusal = _OtherTenant;
            else signIn.Refusal = PolicyRefusal(await _Frontend.Protocols.SmbInForceAsync(realm.TenantId, token).ConfigureAwait(false), SmbAuthMethodEnum.Kerberos);
            if (signIn.Refusal != null) return Array.Empty<KerberosKey>();

            byte[]? keytab = _Frontend.Kerberos.Keytab(realm);
            IReadOnlyList<KerberosKey> keys = keytab == null
                ? Array.Empty<KerberosKey>()
                : await new OpenCifsKerberosKeytabAcceptor(KerberosKeytab.Read(keytab)).GetServiceKeysAsync(request, token).ConfigureAwait(false);
            if (keys.Count == 0) signIn.Refusal = "the keytab of realm " + realm.Realm + (keytab == null ? " is missing or does not decrypt" : " has no key of " + request.ServiceName);
            return keys;
        }

        // The user of a principal, in the tenant of the realm that issued the ticket.
        private async Task<KerberosResolution> ResolveAsync(string clientRealm, string clientName, string serviceRealm, CancellationToken token)
        {
            KerberosRealm? issuer = await _Frontend.Kerberos.FindAsync(serviceRealm, token).ConfigureAwait(false);
            if (issuer == null || !issuer.Active) return KerberosResolution.Refuse(issuer, "realm " + serviceRealm + (issuer == null ? " is not registered" : " is disabled"));
            if (issuer.KeytabEncrypted == null) return KerberosResolution.Refuse(issuer, "realm " + serviceRealm + " has no keytab");
            KerberosResolution resolution = await _Frontend.Kerberos.ResolveAsync(clientRealm, clientName, token).ConfigureAwait(false);
            if (resolution.Realm == null) return KerberosResolution.Refuse(issuer, resolution.Refusal ?? "realm " + clientRealm + " is not registered");
            if (!String.Equals(resolution.Realm.TenantId, issuer.TenantId, StringComparison.Ordinal))
                return KerberosResolution.Refuse(issuer, "a ticket of realm " + issuer.Realm + " names a client of realm " + clientRealm + ", which its tenant has not registered");
            return resolution;
        }

        private async Task<AuthenticationContext?> RecheckKerberosAsync(SmbSignIn signIn, CancellationToken token)
        {
            int at = signIn.UserName.LastIndexOf('@');
            KerberosResolution resolution = await ResolveAsync(signIn.UserName.Substring(at + 1), signIn.UserName.Substring(0, Math.Max(at, 0)), signIn.ServiceRealm, token).ConfigureAwait(false);
            return await _Frontend.Authentication.RecheckKerberosAsync(signIn, resolution, token).ConfigureAwait(false);
        }

        // OpenCIFS refused a ticket: for a reason of its own, which the line gives, or because of an answer above.
        private void OnKerberosFailed(string message)
        {
            SmbSignIn? failed = null;
            lock (_SignInLock)
            {
                failed = _Pending.FindLast(pending => pending.Method == SmbAuthMethodEnum.Kerberos && pending.Refusal != null);
                if (failed != null) _Pending.Remove(failed);
            }

            if (failed == null)
            {
                int at = message.IndexOf(_KerberosReason, StringComparison.Ordinal);
                string reason = at < 0 ? message : message.Substring(at + _KerberosReason.Length);
                failed = new SmbSignIn(NewContext("SESSION_SETUP", null)) { Method = SmbAuthMethodEnum.Kerberos, Refusal = reason.Length <= _MaxReason ? reason : reason.Substring(0, _MaxReason) };
                failed.Context.Authentication.Scheme = AuthSchemeEnum.Kerberos;
            }

            _ = FailAsync(failed, null);
        }
    }
}
