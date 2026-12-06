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
    /// Memory-mode operations for bits (<see cref="IBitEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryBitOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryBitOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IBitEngine.BitSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BitValueResult> BitSetAsync(DataTypeContext context, BitSetRequest request, CancellationToken token)
        {
            throw new NotImplementedException("BitSetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BitValueResult> BitGetAsync(DataTypeContext context, BitGetRequest request, CancellationToken token)
        {
            throw new NotImplementedException("BitGetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> BitCountAsync(DataTypeContext context, BitCountRequest request, CancellationToken token)
        {
            throw new NotImplementedException("BitCountAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitPositionAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> BitPositionAsync(DataTypeContext context, BitPositionRequest request, CancellationToken token)
        {
            throw new NotImplementedException("BitPositionAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitOperationAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> BitOperationAsync(DataTypeContext context, BitOperationRequest request, CancellationToken token)
        {
            throw new NotImplementedException("BitOperationAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitFieldAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BitFieldResult> BitFieldAsync(DataTypeContext context, BitFieldRequest request, CancellationToken token)
        {
            throw new NotImplementedException("BitFieldAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IBitEngine.BitRangeIntArrayAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BitOffsetsResult> BitRangeIntArrayAsync(DataTypeContext context, BitRangeIntArrayRequest request, CancellationToken token)
        {
            throw new NotImplementedException("BitRangeIntArrayAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
