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
    /// Memory-mode operations for keys (<see cref="IKeyEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryKeyOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryKeyOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IKeyEngine.KeyDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> KeyDeleteAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyDeleteAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyExistsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> KeyExistsAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyExistsAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyTouchAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> KeyTouchAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyTouchAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyTypeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeyTypeResult> KeyTypeAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyTypeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyRenameAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> KeyRenameAsync(DataTypeContext context, KeyRenameRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyRenameAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyCopyAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> KeyCopyAsync(DataTypeContext context, KeyCopyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyCopyAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> KeyMoveAsync(DataTypeContext context, KeyMoveRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyMoveAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyExpireAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> KeyExpireAsync(DataTypeContext context, KeyExpireRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyExpireAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyPersistAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> KeyPersistAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyPersistAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyExpiryAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeyExpiryResult> KeyExpiryAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyExpiryAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeyScanResult> KeyScanAsync(DataTypeContext context, KeyScanRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyScanAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyListAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeyListResult> KeyListAsync(DataTypeContext context, KeyPatternRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyListAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyRandomAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeyRandomResult> KeyRandomAsync(DataTypeContext context, EmptyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyRandomAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> KeyCountAsync(DataTypeContext context, EmptyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyCountAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyFlushAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<OkResult> KeyFlushAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyFlushAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyObjectAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeyObjectResult> KeyObjectAsync(DataTypeContext context, KeyObjectRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyObjectAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyMemoryUsageAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeyMemoryUsageResult> KeyMemoryUsageAsync(DataTypeContext context, KeyMemoryUsageRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeyMemoryUsageAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeySortAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<KeySortResult> KeySortAsync(DataTypeContext context, KeySortRequest request, CancellationToken token)
        {
            throw new NotImplementedException("KeySortAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
