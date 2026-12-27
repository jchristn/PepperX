namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Kerberos;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Kerberos realms of tenants (archive/FILE_PROTOCOLS_PLAN.md "Kerberos per tenant", FP9.2a): registration (a realm belongs to
    /// one tenant in the system), the service keytab (encrypted at rest with <c>Auth.SecretEncryptionKey</c> like
    /// credential secrets, never returned), principal mappings, and resolving a ticket's client principal to a user.
    /// Thread-safe.
    /// </summary>
    public class KerberosRealmService
    {
        /// <summary>
        /// Most KDC addresses per realm.
        /// </summary>
        public const int MaxKdcs = 16;

        /// <summary>
        /// Longest realm name.
        /// </summary>
        public const int MaxRealmLength = 255;

        /// <summary>
        /// Longest principal name.
        /// </summary>
        public const int MaxPrincipalLength = 512;

        private static readonly Regex _RealmPattern = new Regex("^[A-Z0-9]([A-Z0-9._-]*[A-Z0-9])?$", RegexOptions.CultureInvariant);
        private static readonly Regex _DomainPattern = new Regex("^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$", RegexOptions.CultureInvariant);
        private readonly DatabaseDriverBase _Database;
        private readonly SecretProtector _Secrets;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Database.</param>
        /// <param name="secrets">Protects keytabs at rest.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public KerberosRealmService(DatabaseDriverBase database, SecretProtector secrets)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        }

        /// <summary>
        /// Register a realm.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm.</returns>
        /// <exception cref="IdentityRuleException">A field is invalid, or the realm is registered already (by any tenant).</exception>
        public async Task<KerberosRealm> CreateAsync(string tenantId, KerberosRealmRequest request, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentNullException.ThrowIfNull(request);
            KerberosRealm realm = new KerberosRealm();
            realm.TenantId = tenantId;
            realm.Realm = NormalizeRealm(request.Realm);
            Apply(realm, request);
            if (await _Database.KerberosRealms.ReadByRealmAsync(realm.Realm, token).ConfigureAwait(false) != null) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "Realm " + realm.Realm + " is registered already; a realm belongs to one tenant.");
            return await _Database.KerberosRealms.CreateAsync(realm, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a realm of a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Realm record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm.</returns>
        /// <exception cref="IdentityRuleException">It does not exist.</exception>
        public async Task<KerberosRealm> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await _Database.KerberosRealms.ReadAsync(tenantId, id, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Kerberos realm not found.");
        }

        /// <summary>
        /// List a tenant's realms.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public Task<EnumerationResult<KerberosRealm>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return _Database.KerberosRealms.EnumerateAsync(tenantId, query, token);
        }

        /// <summary>
        /// Change a realm's KDCs, mapping rule, or state.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Realm record.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm.</returns>
        /// <exception cref="IdentityRuleException">It does not exist, a field is invalid, or the name would change.</exception>
        public async Task<KerberosRealm> UpdateAsync(string tenantId, string id, KerberosRealmRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            KerberosRealm realm = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (request.Realm != null && !String.Equals(NormalizeRealm(request.Realm), realm.Realm, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A realm's name cannot change; register the new realm instead.");
            Apply(realm, request);
            return await _Database.KerberosRealms.UpdateAsync(realm, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Kerberos realm not found.");
        }

        /// <summary>
        /// Delete a realm with its keytab and mappings.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Realm record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The deleted realm.</returns>
        /// <exception cref="IdentityRuleException">It does not exist.</exception>
        public async Task<KerberosRealm> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            KerberosRealm realm = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            await _Database.KerberosRealms.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
            return realm;
        }

        /// <summary>
        /// Store a realm's service keytab, replacing any before it.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Realm record.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm with the keytab's entries.</returns>
        /// <exception cref="IdentityRuleException">The realm does not exist, or the keytab is not usable for it.</exception>
        public async Task<KerberosRealm> UploadKeytabAsync(string tenantId, string id, KerberosKeytabRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            KerberosRealm realm = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (String.IsNullOrWhiteSpace(request.KeytabBase64)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "keytabBase64 is required.");
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(request.KeytabBase64.Trim());
            }
            catch (FormatException)
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "keytabBase64 is not base64.");
            }

            List<KerberosKeytabEntry> entries;
            try
            {
                entries = KeytabSummary.Read(bytes);
            }
            catch (FormatException ex)
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The keytab cannot be read: " + ex.Message);
            }

            bool usable = false;
            foreach (KerberosKeytabEntry entry in entries)
            {
                if (entry.Supported && (entry.Principal.StartsWith("nfs/", StringComparison.OrdinalIgnoreCase) || entry.Principal.StartsWith("cifs/", StringComparison.OrdinalIgnoreCase)) && entry.Principal.EndsWith("@" + realm.Realm, StringComparison.Ordinal)) usable = true;
            }

            if (!usable) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The keytab holds no AES key of an nfs/ or cifs/ principal of " + realm.Realm + " (aes256-cts-hmac-sha1-96, aes128-cts-hmac-sha1-96, or the SHA-2 variants).");
            realm.KeytabEncrypted = _Secrets.Protect(Convert.ToBase64String(bytes));
            realm.KeytabEntries = entries;
            realm.KeytabUploadedUtc = DateTime.UtcNow;
            return await _Database.KerberosRealms.UpdateAsync(realm, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Kerberos realm not found.");
        }

        /// <summary>
        /// Remove a realm's keytab; its tickets are refused until a new one is uploaded.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Realm record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm.</returns>
        /// <exception cref="IdentityRuleException">The realm does not exist.</exception>
        public async Task<KerberosRealm> RemoveKeytabAsync(string tenantId, string id, CancellationToken token = default)
        {
            KerberosRealm realm = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            realm.KeytabEncrypted = null;
            realm.KeytabEntries = new List<KerberosKeytabEntry>();
            realm.KeytabUploadedUtc = null;
            return await _Database.KerberosRealms.UpdateAsync(realm, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Kerberos realm not found.");
        }

        /// <summary>
        /// The registration of a realm, whichever tenant has it.
        /// </summary>
        /// <param name="realmName">Realm, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm, or null when no tenant registered it.</returns>
        public async Task<KerberosRealm?> FindAsync(string realmName, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(realmName)) return null;
            return await _Database.KerberosRealms.ReadByRealmAsync(realmName.ToUpperInvariant(), token).ConfigureAwait(false);
        }

        /// <summary>
        /// The keytab bytes of a realm, decrypted, for the ticket acceptor.
        /// </summary>
        /// <param name="realm">Realm record.</param>
        /// <returns>The bytes, or null when none is stored or it cannot be decrypted (a changed secret key).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="realm"/> is null.</exception>
        public byte[]? Keytab(KerberosRealm realm)
        {
            ArgumentNullException.ThrowIfNull(realm);
            string? plain;
            if (!_Secrets.TryUnprotect(realm.KeytabEncrypted, out plain) || String.IsNullOrEmpty(plain)) return null;
            return Convert.FromBase64String(plain);
        }

        /// <summary>
        /// Map a principal of a realm to a user.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="realmId">Realm record.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping.</returns>
        /// <exception cref="IdentityRuleException">The realm or user does not exist, the principal is invalid, or it is
        /// mapped already.</exception>
        public async Task<KerberosPrincipalMap> MapAsync(string tenantId, string realmId, KerberosPrincipalMapRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            KerberosRealm realm = await ReadAsync(tenantId, realmId, token).ConfigureAwait(false);
            string principal = (request.Principal ?? String.Empty).Trim();
            if (principal.Length == 0) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "principal is required.");
            if (principal.Length > MaxPrincipalLength) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "principal is longer than " + MaxPrincipalLength + " characters.");
            if (principal.Contains('@')) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "principal is the name without the realm (alice, not alice@" + realm.Realm + ").");
            if (String.IsNullOrEmpty(request.UserId)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "userId is required.");
            User user = await _Database.Users.ReadAsync(tenantId, request.UserId, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "User not found.");
            if (await _Database.KerberosRealms.ReadMapByPrincipalAsync(realm.Id, principal, token).ConfigureAwait(false) != null) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "Principal " + principal + " is mapped already; remove its mapping first.");
            KerberosPrincipalMap map = new KerberosPrincipalMap { TenantId = tenantId, RealmId = realm.Id, Principal = principal, UserId = user.Id };
            return await _Database.KerberosRealms.CreateMapAsync(map, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a mapping of a realm.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="realmId">Realm record.</param>
        /// <param name="id">Mapping.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping.</returns>
        /// <exception cref="IdentityRuleException">It does not exist under this realm.</exception>
        public async Task<KerberosPrincipalMap> ReadMapAsync(string tenantId, string realmId, string id, CancellationToken token = default)
        {
            KerberosPrincipalMap? map = await _Database.KerberosRealms.ReadMapAsync(tenantId, id, token).ConfigureAwait(false);
            if (map == null || !String.Equals(map.RealmId, realmId, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Principal mapping not found.");
            return map;
        }

        /// <summary>
        /// List a realm's mappings.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="realmId">Realm record.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="IdentityRuleException">The realm does not exist.</exception>
        public async Task<EnumerationResult<KerberosPrincipalMap>> EnumerateMapsAsync(string tenantId, string realmId, EnumerationQuery query, CancellationToken token = default)
        {
            await ReadAsync(tenantId, realmId, token).ConfigureAwait(false);
            return await _Database.KerberosRealms.EnumerateMapsAsync(tenantId, realmId, query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Remove a mapping.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="realmId">Realm record.</param>
        /// <param name="id">Mapping.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The removed mapping.</returns>
        /// <exception cref="IdentityRuleException">It does not exist.</exception>
        public async Task<KerberosPrincipalMap> UnmapAsync(string tenantId, string realmId, string id, CancellationToken token = default)
        {
            KerberosPrincipalMap map = await ReadMapAsync(tenantId, realmId, id, token).ConfigureAwait(false);
            await _Database.KerberosRealms.DeleteMapAsync(tenantId, id, token).ConfigureAwait(false);
            return map;
        }

        /// <summary>
        /// Who a client principal is: its realm's tenant, and the user an explicit mapping names, else the one the realm's
        /// rule finds. Refused when the realm is unknown or inactive, or the principal maps to no active user.
        /// </summary>
        /// <param name="realmName">The ticket's client realm.</param>
        /// <param name="principal">The client principal name without the realm.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The resolution. Never null.</returns>
        public async Task<KerberosResolution> ResolveAsync(string realmName, string principal, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(realmName) || String.IsNullOrEmpty(principal)) return KerberosResolution.Refuse(null, "no principal");
            KerberosRealm? realm = await _Database.KerberosRealms.ReadByRealmAsync(realmName.ToUpperInvariant(), token).ConfigureAwait(false);
            if (realm == null) return KerberosResolution.Refuse(null, "realm " + realmName + " is not registered");
            if (!realm.Active) return KerberosResolution.Refuse(realm, "realm " + realm.Realm + " is disabled");
            User? user = null;
            KerberosPrincipalMap? map = await _Database.KerberosRealms.ReadMapByPrincipalAsync(realm.Id, principal, token).ConfigureAwait(false);
            if (map != null)
            {
                user = await _Database.Users.ReadAsync(realm.TenantId, map.UserId, token).ConfigureAwait(false);
            }
            else if (!principal.Contains('/'))
            {
                if (realm.MappingRule == PrincipalMappingRuleEnum.PrincipalAsEmail) user = await _Database.Users.ReadByEmailAsync(realm.TenantId, (principal + "@" + realm.Realm).ToLowerInvariant(), token).ConfigureAwait(false);
                else if (realm.MappingRule == PrincipalMappingRuleEnum.NameAtDomain && !String.IsNullOrEmpty(realm.MappingDomain)) user = await _Database.Users.ReadByEmailAsync(realm.TenantId, (principal + "@" + realm.MappingDomain).ToLowerInvariant(), token).ConfigureAwait(false);
            }

            if (user == null) return KerberosResolution.Refuse(realm, "principal " + principal + "@" + realm.Realm + " maps to no user");
            if (!user.Active) return KerberosResolution.Refuse(realm, "principal " + principal + "@" + realm.Realm + " maps to a disabled user");
            return new KerberosResolution { Realm = realm, User = user };
        }

        /// <summary>
        /// Who a verified ticket's client is. A realm is registered by one tenant, so the realm that issued the ticket names the
        /// tenant; the client's principal must map to a user of that same tenant, because whoever holds a realm's keytab can make
        /// tickets that name anyone.
        /// </summary>
        /// <param name="clientRealm">The ticket's client realm.</param>
        /// <param name="clientName">The client principal name without the realm.</param>
        /// <param name="serviceRealm">The realm whose key the ticket was checked with.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The resolution. Never null.</returns>
        public async Task<KerberosResolution> ResolveTicketAsync(string clientRealm, string clientName, string serviceRealm, CancellationToken token = default)
        {
            KerberosRealm? issuer = await FindAsync(serviceRealm, token).ConfigureAwait(false);
            if (issuer == null || !issuer.Active) return KerberosResolution.Refuse(issuer, "realm " + serviceRealm + (issuer == null ? " is not registered" : " is disabled"));
            if (issuer.KeytabEncrypted == null) return KerberosResolution.Refuse(issuer, "realm " + serviceRealm + " has no keytab");
            KerberosResolution resolution = await ResolveAsync(clientRealm, clientName, token).ConfigureAwait(false);
            if (resolution.Realm == null) return KerberosResolution.Refuse(issuer, resolution.Refusal ?? "realm " + clientRealm + " is not registered");
            if (!String.Equals(resolution.Realm.TenantId, issuer.TenantId, StringComparison.Ordinal))
                return KerberosResolution.Refuse(issuer, "a ticket of realm " + issuer.Realm + " names a client of realm " + clientRealm + ", which its tenant has not registered");
            return resolution;
        }

        private static void Apply(KerberosRealm realm, KerberosRealmRequest request)
        {
            if (request.Kdcs != null)
            {
                if (request.Kdcs.Count > MaxKdcs) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "At most " + MaxKdcs + " KDCs.");
                List<string> kdcs = new List<string>();
                foreach (string kdc in request.Kdcs)
                {
                    string trimmed = (kdc ?? String.Empty).Trim();
                    if (trimmed.Length == 0 || trimmed.Length > MaxRealmLength || trimmed.Contains(' ')) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A KDC is host or host:port.");
                    kdcs.Add(trimmed);
                }

                realm.Kdcs = kdcs;
            }

            if (request.MappingRule != null)
            {
                if (!Enum.IsDefined(request.MappingRule.Value)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "mappingRule must be Explicit, PrincipalAsEmail, or NameAtDomain.");
                realm.MappingRule = request.MappingRule.Value;
            }

            if (request.MappingDomain != null)
            {
                string domain = request.MappingDomain.Trim().ToLowerInvariant();
                if (domain.Length > 0 && (domain.Length > MaxRealmLength || !_DomainPattern.IsMatch(domain))) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "mappingDomain is not a domain name.");
                realm.MappingDomain = domain.Length == 0 ? null : domain;
            }

            if (request.Active != null) realm.Active = request.Active.Value;
            if (realm.MappingRule == PrincipalMappingRuleEnum.NameAtDomain && String.IsNullOrEmpty(realm.MappingDomain)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "mappingRule NameAtDomain needs mappingDomain.");
        }

        private static string NormalizeRealm(string? value)
        {
            string realm = (value ?? String.Empty).Trim().ToUpperInvariant();
            if (realm.Length == 0) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "realm is required.");
            if (realm.Length > MaxRealmLength || !_RealmPattern.IsMatch(realm)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "realm is a Kerberos realm name such as CORP.EXAMPLE (letters, digits, dots, dashes, underscores).");
            return realm;
        }
    }
}
