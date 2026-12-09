namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.Resp;

    /// <summary>
    /// A stand-in for the container namespace (W7) behind the RESP data plane: database index <c>n</c> of a tenant is
    /// the frontend container <c>resp&lt;n&gt;</c>, and every frontend name maps to the backend name
    /// <c>wx-&lt;tenant hash&gt;-&lt;name&gt;</c> with resource ID <c>wct_&lt;tenant hash&gt;_&lt;name&gt;</c>. Names and
    /// indexes added to <see cref="Refused"/> resolve to null (unknown, and the principal may not create them).
    /// Thread-safe.
    /// </summary>
    public sealed class FakeRespContainerResolver : IRespContainerResolver
    {
        /// <summary>
        /// Frontend names (<c>resp&lt;n&gt;</c> for indexes) that resolve to null for every tenant.
        /// </summary>
        public ConcurrentDictionary<string, byte> Refused { get; } = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        /// <summary>
        /// Resolutions served.
        /// </summary>
        public int Calls
        {
            get
            {
                return Volatile.Read(ref _Calls);
            }
        }

        private int _Calls = 0;

        /// <inheritdoc />
        public Task<RespContainerTarget?> ResolveIndexAsync(RequestContext context, int index, CancellationToken token)
        {
            return ResolveNameAsync(context, "resp" + index.ToString(CultureInfo.InvariantCulture), token);
        }

        /// <inheritdoc />
        public Task<RespContainerTarget?> ResolveNameAsync(RequestContext context, string name, CancellationToken token)
        {
            Interlocked.Increment(ref _Calls);
            if (context.TenantId == null || Refused.ContainsKey(name) || !Valid(name)) return Task.FromResult<RespContainerTarget?>(null);
            string hash = Hash(context.TenantId);
            return Task.FromResult<RespContainerTarget?>(new RespContainerTarget(name, Backend(context.TenantId, name), "wct_" + hash + "_" + name));
        }

        /// <summary>
        /// The backend container name for a tenant's frontend name.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <returns>Backend name.</returns>
        public static string Backend(string tenantId, string name)
        {
            return "wx-" + Hash(tenantId) + "-" + name;
        }

        /// <summary>
        /// The resource ID for a tenant's frontend name.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <returns>Resource ID.</returns>
        public static string ResourceId(string tenantId, string name)
        {
            return "wct_" + Hash(tenantId) + "_" + name;
        }

        private static string Hash(string tenantId)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tenantId))).Substring(0, 12).ToLowerInvariant();
        }

        private static bool Valid(string name)
        {
            if (name.Length < 3 || name.Length > 40) return false;
            foreach (char c in name)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')) return false;
            }

            return name[0] != '-' && name[name.Length - 1] != '-';
        }
    }
}
