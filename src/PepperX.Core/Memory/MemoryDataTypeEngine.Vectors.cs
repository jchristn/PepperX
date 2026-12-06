namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Memory.Engine;

    /// <summary>
    /// Vector set commands (<see cref="IVectorSetEngine"/>, D31) of the Memory engine.
    /// </summary>
    public sealed partial class MemoryDataTypeEngine
    {
        #region Private-Members-Vectors

        private MemoryVectorSetOperations? _VectorSetOperations = null;

        private MemoryVectorSetOperations VectorSets
        {
            get
            {
                if (_VectorSetOperations == null) _VectorSetOperations = new MemoryVectorSetOperations(_Core);
                return _VectorSetOperations;
            }
        }

        #endregion

        #region Public-Methods-Vectors

        /// <inheritdoc/>
        public Task<BooleanResult> VectorAddAsync(DataTypeContext context, VectorAddRequest request, CancellationToken token = default)
        {
            return VectorSets.AddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc/>
        public Task<VectorSimilarityResult> VectorSimilarityAsync(DataTypeContext context, VectorSimilarityRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.Similarity(set, request), token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorRemoveAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            return VectorSets.RemoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc/>
        public Task<CountResult> VectorCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.Cardinality(set), token);
        }

        /// <inheritdoc/>
        public Task<CountResult> VectorDimensionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.Dimension(set), token);
        }

        /// <inheritdoc/>
        public Task<VectorEmbeddingResult> VectorEmbeddingAsync(DataTypeContext context, VectorEmbeddingRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.Embedding(set, request), token);
        }

        /// <inheritdoc/>
        public Task<VectorAttributeResult> VectorGetAttributeAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.GetAttribute(set, request), token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorSetAttributeAsync(DataTypeContext context, VectorSetAttributeRequest request, CancellationToken token = default)
        {
            return VectorSets.SetAttributeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc/>
        public Task<VectorInfoResult> VectorInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.Info(set), token);
        }

        /// <inheritdoc/>
        public Task<VectorLinksResult> VectorLinksAsync(DataTypeContext context, VectorLinksRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.Links(set, request), token);
        }

        /// <inheritdoc/>
        public Task<VectorElementsResult> VectorRandomMemberAsync(DataTypeContext context, VectorRandomMemberRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.RandomMember(set, request), token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorIsMemberAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.IsMember(set, request), token);
        }

        /// <inheritdoc/>
        public Task<VectorElementsResult> VectorRangeAsync(DataTypeContext context, VectorRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return VectorSets.ReadAsync(Checked(context), request.Key, set => VectorSetOperations.Range(set, request), token);
        }

        #endregion
    }
}
