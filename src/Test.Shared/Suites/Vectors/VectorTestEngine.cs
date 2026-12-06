namespace Test.Shared.Suites.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// An in-test vector set engine over a dictionary of keys, calling <see cref="VectorSetOperations"/> exactly as the
    /// real engines will (key lookup, <c>WRONGTYPE</c>, store or delete after writes). Other key types are held as
    /// byte arrays so <c>WRONGTYPE</c> can be checked. One lock serializes every command.
    /// </summary>
    internal sealed class VectorTestEngine : IVectorSetEngine
    {
        #region Internal-Members

        /// <summary>
        /// Exact-scan threshold passed to <see cref="VectorSetOperations.Similarity"/> (0 for Redis's behavior).
        /// </summary>
        internal int ExactScanThreshold { get; set; } = 0;

        /// <summary>
        /// Seed for created sets, or null.
        /// </summary>
        internal int? Seed { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, object> _Values = new Dictionary<string, object>(StringComparer.Ordinal);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Store a string value (to provoke <c>WRONGTYPE</c>).
        /// </summary>
        internal void SetString(string key, byte[] value)
        {
            lock (_Lock) _Values[key] = value;
        }

        /// <summary>
        /// Whether a key exists.
        /// </summary>
        internal bool Exists(string key)
        {
            lock (_Lock) return _Values.ContainsKey(key);
        }

        /// <summary>
        /// The set at a key, or null.
        /// </summary>
        internal VectorSet? Get(string key)
        {
            lock (_Lock)
            {
                object? value;
                if (!_Values.TryGetValue(key, out value)) return null;
                return value as VectorSet;
            }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public Task<BooleanResult> VectorAddAsync(DataTypeContext context, VectorAddRequest request, CancellationToken token = default)
        {
            lock (_Lock)
            {
                VectorSet? set = Lookup(request.Key);
                BooleanResult result = VectorSetOperations.Add(ref set, request, Seed);
                Store(request.Key, set);
                return Task.FromResult(result);
            }
        }

        /// <inheritdoc/>
        public Task<VectorSimilarityResult> VectorSimilarityAsync(DataTypeContext context, VectorSimilarityRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.Similarity(Lookup(request.Key), request, ExactScanThreshold));
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorRemoveAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            lock (_Lock)
            {
                VectorSet? set = Lookup(request.Key);
                bool existed = set != null;
                BooleanResult result = VectorSetOperations.Remove(ref set, request);
                if (existed) Store(request.Key, set);
                return Task.FromResult(result);
            }
        }

        /// <inheritdoc/>
        public Task<CountResult> VectorCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.Cardinality(Lookup(request.Key)));
        }

        /// <inheritdoc/>
        public Task<CountResult> VectorDimensionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            lock (_Lock)
            {
                if (!_Values.ContainsKey(request.Key)) throw new CommandException(VectorSetErrors.KeyDoesNotExist);
                return Task.FromResult(VectorSetOperations.Dimension(Lookup(request.Key)));
            }
        }

        /// <inheritdoc/>
        public Task<VectorEmbeddingResult> VectorEmbeddingAsync(DataTypeContext context, VectorEmbeddingRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.Embedding(Lookup(request.Key), request));
        }

        /// <inheritdoc/>
        public Task<VectorAttributeResult> VectorGetAttributeAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.GetAttribute(Lookup(request.Key), request));
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorSetAttributeAsync(DataTypeContext context, VectorSetAttributeRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.SetAttribute(Lookup(request.Key), request));
        }

        /// <inheritdoc/>
        public Task<VectorInfoResult> VectorInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.Info(Lookup(request.Key)));
        }

        /// <inheritdoc/>
        public Task<VectorLinksResult> VectorLinksAsync(DataTypeContext context, VectorLinksRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.Links(Lookup(request.Key), request));
        }

        /// <inheritdoc/>
        public Task<VectorElementsResult> VectorRandomMemberAsync(DataTypeContext context, VectorRandomMemberRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.RandomMember(Lookup(request.Key), request));
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorIsMemberAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.IsMember(Lookup(request.Key), request));
        }

        /// <inheritdoc/>
        public Task<VectorElementsResult> VectorRangeAsync(DataTypeContext context, VectorRangeRequest request, CancellationToken token = default)
        {
            lock (_Lock) return Task.FromResult(VectorSetOperations.Range(Lookup(request.Key), request));
        }

        #endregion

        #region Private-Methods

        private VectorSet? Lookup(string key)
        {
            object? value;
            if (!_Values.TryGetValue(key, out value)) return null;
            VectorSet? set = value as VectorSet;
            if (set == null) throw new CommandException(RedisErrors.WrongType);
            return set;
        }

        private void Store(string key, VectorSet? set)
        {
            if (set == null) _Values.Remove(key);
            else _Values[key] = set;
        }

        #endregion
    }
}
