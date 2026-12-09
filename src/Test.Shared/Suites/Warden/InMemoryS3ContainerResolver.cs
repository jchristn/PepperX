namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.S3;

    /// <summary>
    /// Test fake for <see cref="IS3ContainerResolver"/> until W7's namespace service lands: mappings in memory, per
    /// tenant, with <c>Provisioning</c> and <c>Deleting</c> states and <c>wx-</c> backend names. Thread-safe.
    /// </summary>
    public sealed class InMemoryS3ContainerResolver : IS3ContainerResolver
    {
        private const string _Alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        private readonly object _Lock = new object();
        private readonly Dictionary<string, S3BucketMapping> _Mappings = new Dictionary<string, S3BucketMapping>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _States = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Names refused as reserved.
        /// </summary>
        public HashSet<string> ReservedNames { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Completed creates, by outcome, for assertions.
        /// </summary>
        public List<string> Completions { get; } = new List<string>();

        /// <summary>
        /// Add an active mapping directly (adoption of an existing backend container).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="backendName">Backend name, or null for a new one.</param>
        /// <returns>The mapping.</returns>
        public S3BucketMapping Add(string tenantId, string name, string? backendName = null)
        {
            S3BucketMapping mapping = NewMapping(tenantId, name);
            if (backendName != null) mapping.BackendName = backendName;
            lock (_Lock)
            {
                _Mappings[Key(tenantId, name)] = mapping;
                _States[Key(tenantId, name)] = "Active";
            }

            return mapping;
        }

        /// <summary>
        /// The state of a mapping (<c>Provisioning</c>, <c>Active</c>, <c>Deleting</c>), or null when absent.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <returns>The state, or null.</returns>
        public string? StateOf(string tenantId, string name)
        {
            lock (_Lock)
            {
                string? state;
                return _States.TryGetValue(Key(tenantId, name), out state) ? state : null;
            }
        }

        /// <inheritdoc />
        public Task<S3BucketMapping?> ResolveAsync(string tenantId, string bucketName, CancellationToken token = default)
        {
            lock (_Lock)
            {
                S3BucketMapping? mapping;
                string key = Key(tenantId, bucketName);
                if (_Mappings.TryGetValue(key, out mapping) && _States[key] == "Active") return Task.FromResult<S3BucketMapping?>(Copy(mapping));
                return Task.FromResult<S3BucketMapping?>(null);
            }
        }

        /// <inheritdoc />
        public Task<List<S3BucketMapping>> ListAsync(string tenantId, CancellationToken token = default)
        {
            List<S3BucketMapping> result = new List<S3BucketMapping>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, S3BucketMapping> pair in _Mappings)
                {
                    if (pair.Value.TenantId == tenantId && _States[pair.Key] == "Active") result.Add(Copy(pair.Value));
                }
            }

            result.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<S3BucketMapping?> BeginCreateAsync(string tenantId, string bucketName, CancellationToken token = default)
        {
            if (ReservedNames.Contains(bucketName)) throw new ArgumentException("The name is reserved.", nameof(bucketName));
            lock (_Lock)
            {
                string key = Key(tenantId, bucketName);
                if (_Mappings.ContainsKey(key)) return Task.FromResult<S3BucketMapping?>(null);
                S3BucketMapping mapping = NewMapping(tenantId, bucketName);
                _Mappings[key] = mapping;
                _States[key] = "Provisioning";
                return Task.FromResult<S3BucketMapping?>(Copy(mapping));
            }
        }

        /// <inheritdoc />
        public Task CompleteCreateAsync(S3BucketMapping mapping, bool succeeded, CancellationToken token = default)
        {
            lock (_Lock)
            {
                string key = Key(mapping.TenantId, mapping.Name);
                Completions.Add("create:" + mapping.Name + ":" + succeeded);
                if (succeeded) _States[key] = "Active";
                else
                {
                    _Mappings.Remove(key);
                    _States.Remove(key);
                }
            }

            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> BeginDeleteAsync(S3BucketMapping mapping, CancellationToken token = default)
        {
            lock (_Lock)
            {
                string key = Key(mapping.TenantId, mapping.Name);
                string? state;
                if (!_States.TryGetValue(key, out state) || state != "Active") return Task.FromResult(false);
                _States[key] = "Deleting";
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task CompleteDeleteAsync(S3BucketMapping mapping, bool succeeded, CancellationToken token = default)
        {
            lock (_Lock)
            {
                string key = Key(mapping.TenantId, mapping.Name);
                Completions.Add("delete:" + mapping.Name + ":" + succeeded);
                if (succeeded)
                {
                    _Mappings.Remove(key);
                    _States.Remove(key);
                }
                else if (_States.ContainsKey(key))
                {
                    _States[key] = "Active";
                }
            }

            return Task.CompletedTask;
        }

        private static S3BucketMapping NewMapping(string tenantId, string name)
        {
            S3BucketMapping mapping = new S3BucketMapping();
            mapping.TenantId = tenantId;
            mapping.Name = name;
            mapping.ContainerId = "wct_" + RandomText(20);
            mapping.BackendName = "wx-" + RandomText(20);
            mapping.CreatedUtc = DateTime.UtcNow;
            return mapping;
        }

        private static S3BucketMapping Copy(S3BucketMapping mapping)
        {
            S3BucketMapping copy = new S3BucketMapping();
            copy.TenantId = mapping.TenantId;
            copy.ContainerId = mapping.ContainerId;
            copy.Name = mapping.Name;
            copy.BackendName = mapping.BackendName;
            copy.CreatedUtc = mapping.CreatedUtc;
            return copy;
        }

        private static string RandomText(int length)
        {
            char[] chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = _Alphabet[RandomNumberGenerator.GetInt32(_Alphabet.Length)];
            return new string(chars);
        }

        private static string Key(string tenantId, string name)
        {
            return tenantId + "\n" + name;
        }
    }
}
