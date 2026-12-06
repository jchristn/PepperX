namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for hashes (<see cref="IHashEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryHashOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryHashOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IHashEngine.HashSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> HashSetAsync(DataTypeContext context, HashSetRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashSetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashValuesResult> HashGetAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashGetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetAllAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashEntriesResult> HashGetAllAsync(DataTypeContext context, HashGetAllRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashGetAllAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> HashDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashDeleteAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashExistsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> HashExistsAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashExistsAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> HashLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashLengthAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashStringLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> HashStringLengthAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashStringLengthAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashIncrementAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashIncrementResult> HashIncrementAsync(DataTypeContext context, HashIncrementRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashIncrementAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashIncrementFloatAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashIncrementFloatResult> HashIncrementFloatAsync(DataTypeContext context, HashIncrementFloatRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashIncrementFloatAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashRandomFieldAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashEntriesResult> HashRandomFieldAsync(DataTypeContext context, HashRandomFieldRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashRandomFieldAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashScanResult> HashScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashScanAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashValuesResult> HashGetDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashGetDeleteAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashValuesResult> HashGetExAsync(DataTypeContext context, HashGetExRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashGetExAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashSetExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> HashSetExAsync(DataTypeContext context, HashSetExRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashSetExAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashFieldExpireAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashFieldCodesResult> HashFieldExpireAsync(DataTypeContext context, HashFieldExpireRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashFieldExpireAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashFieldPersistAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashFieldCodesResult> HashFieldPersistAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashFieldPersistAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashFieldExpiryAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<HashFieldExpiryResult> HashFieldExpiryAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            throw new NotImplementedException("HashFieldExpiryAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
