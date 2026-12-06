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
    /// Memory-mode operations for sets (<see cref="ISetEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemorySetOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemorySetOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="ISetEngine.SetAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SetAddAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetAddAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetRemoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SetRemoveAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetRemoveAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetMembersAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SetMembersResult> SetMembersAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetMembersAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetContainsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SetContainsResult> SetContainsAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetContainsAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetCardinalityAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SetMembersResult> SetPopAsync(DataTypeContext context, SetPopRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetPopAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetRandomMemberAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SetMembersResult> SetRandomMemberAsync(DataTypeContext context, SetRandomMemberRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetRandomMemberAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<BooleanResult> SetMoveAsync(DataTypeContext context, SetMoveRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetMoveAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCombineAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SetMembersResult> SetCombineAsync(DataTypeContext context, SetCombineRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetCombineAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCombineStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SetCombineStoreAsync(DataTypeContext context, SetCombineStoreRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetCombineStoreAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCombineCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SetCombineCardinalityAsync(DataTypeContext context, SetCombineCardinalityRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetCombineCardinalityAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SetScanResult> SetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SetScanAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
