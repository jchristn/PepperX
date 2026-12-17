namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// Keeps script policies for connections of the same principal. An entry is dropped when an authorization version it
    /// depends on moves (<see cref="Invalidate"/>), when the scripting settings change, and after
    /// <see cref="Lifetime"/>, which bounds how long a new container stays out of reach. A rebuild that gives the same
    /// document keeps the old instance, so connections that confirmed it do not send it again. Thread-safe.
    /// </summary>
    public sealed class RespScriptPolicyCache
    {
        /// <summary>
        /// How long an entry is used. Default 10 seconds.
        /// </summary>
        public TimeSpan Lifetime { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Policies built so far.
        /// </summary>
        public long Builds
        {
            get
            {
                return Interlocked.Read(ref _Builds);
            }
        }

        private const int _SweepAt = 4096;
        private readonly RespScriptPolicyBuilder _Builder;
        private readonly ConcurrentDictionary<string, RespScriptPolicyEntry> _Entries = new ConcurrentDictionary<string, RespScriptPolicyEntry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _Generations = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private long _Builds = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="builder">Policy builder.</param>
        /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
        public RespScriptPolicyCache(RespScriptPolicyBuilder builder)
        {
            _Builder = builder ?? throw new ArgumentNullException(nameof(builder));
        }

        /// <summary>
        /// The policy for a connection, from the cache or built now.
        /// </summary>
        /// <param name="context">The authenticated connection. Read only.</param>
        /// <param name="selected">The connection's container, or null when none is selected.</param>
        /// <param name="settings">Scripting settings in force.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The policy. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="settings"/> is null.</exception>
        public async Task<RespScriptPolicy> GetAsync(RequestContext context, RespContainerTarget? selected, ScriptingSettings settings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(settings);
            string key = KeyOf(context);
            RespScriptPolicy policy = await ReadAsync(key, context, null, settings, false, token).ConfigureAwait(false);
            if (policy.Considers(selected)) return policy;

            // Selected by name, or by an index that had no container when the policy was built.
            string named = key + "\n" + selected!.BackendName;
            RespScriptPolicyEntry? entry;
            if (!_Entries.TryGetValue(named, out entry) || !IsCurrent(entry, context.TenantId, settings))
            {
                policy = await ReadAsync(key, context, null, settings, true, token).ConfigureAwait(false);
                if (policy.Considers(selected)) return policy;
            }

            return await ReadAsync(named, context, selected, settings, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// An authorization version moved: stop using the policies built before now.
        /// </summary>
        /// <param name="scope">Tenant ID, or <see cref="AuthzScopes.Global"/> for every tenant.</param>
        /// <exception cref="ArgumentException"><paramref name="scope"/> is null or empty.</exception>
        public void Invalidate(string scope)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            _Generations.AddOrUpdate(scope, 1, (string key, long generation) => generation + 1);
        }

        private async Task<RespScriptPolicy> ReadAsync(string key, RequestContext context, RespContainerTarget? selected, ScriptingSettings settings, bool rebuild, CancellationToken token)
        {
            RespScriptPolicyEntry? entry;
            _Entries.TryGetValue(key, out entry);
            if (!rebuild && entry != null && IsCurrent(entry, context.TenantId, settings)) return entry.Policy;

            // Read before the build, so that a change during it makes the new entry stale.
            long generation = GenerationOf(context.TenantId);
            Interlocked.Increment(ref _Builds);
            RespScriptPolicy built = await _Builder.BuildAsync(context, selected, settings, token).ConfigureAwait(false);
            RespScriptPolicy policy = entry != null && String.Equals(entry.Policy.Json, built.Json, StringComparison.Ordinal) && entry.Policy.Considers(selected) ? entry.Policy : built;
            if (_Entries.Count >= _SweepAt) Sweep();
            _Entries[key] = new RespScriptPolicyEntry(policy, generation, settings, DateTime.UtcNow.Add(Lifetime));
            return policy;
        }

        private bool IsCurrent(RespScriptPolicyEntry entry, string? tenantId, ScriptingSettings settings)
        {
            return ReferenceEquals(entry.Settings, settings) && entry.Generation == GenerationOf(tenantId) && DateTime.UtcNow < entry.ExpiresUtc;
        }

        private long GenerationOf(string? tenantId)
        {
            // Both only grow, so the sum changes whenever either does.
            long global;
            long tenant = 0;
            _Generations.TryGetValue(AuthzScopes.Global, out global);
            if (tenantId != null) _Generations.TryGetValue(tenantId, out tenant);
            return global + tenant;
        }

        private void Sweep()
        {
            DateTime now = DateTime.UtcNow;
            foreach (KeyValuePair<string, RespScriptPolicyEntry> entry in _Entries)
            {
                if (entry.Value.ExpiresUtc <= now) _Entries.TryRemove(entry);
            }
        }

        private static string KeyOf(RequestContext context)
        {
            // The flags are part of the key because they come from the connection's context, not from the permission
            // store, and decide more than the stored grants do.
            AuthenticationContext authentication = context.Authentication;
            string principal = authentication.PrincipalType == PrincipalTypeEnum.Credential
                ? authentication.Credential?.Id ?? authentication.PrincipalId ?? String.Empty
                : authentication.User?.Id ?? authentication.Administrator?.Id ?? authentication.PrincipalId ?? String.Empty;
            return (context.TenantId ?? String.Empty) + "\n" + authentication.PrincipalType + "\n" + principal + "\n" + (context.IsAdmin ? "a" : String.Empty) + (context.IsTenantAdmin ? "t" : String.Empty);
        }
    }
}
