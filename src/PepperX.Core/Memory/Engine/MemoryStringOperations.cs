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
    /// Memory-mode operations for strings (<see cref="IStringEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryStringOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryStringOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IStringEngine.StringGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringValueResult> StringGetAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringGetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringSetResult> StringSetAsync(DataTypeContext context, StringSetRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringSetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringGetExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringValueResult> StringGetExAsync(DataTypeContext context, StringGetExRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringGetExAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringGetDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringValueResult> StringGetDeleteAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringGetDeleteAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringMultiGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringMultiGetResult> StringMultiGetAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringMultiGetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringMultiSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringMultiSetResult> StringMultiSetAsync(DataTypeContext context, StringMultiSetRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringMultiSetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StringLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringLengthAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringAppendAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StringAppendAsync(DataTypeContext context, StringAppendRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringAppendAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringGetRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringValueResult> StringGetRangeAsync(DataTypeContext context, StringGetRangeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringGetRangeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringSetRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StringSetRangeAsync(DataTypeContext context, StringSetRangeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringSetRangeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringIncrementAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringIncrementResult> StringIncrementAsync(DataTypeContext context, StringIncrementRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringIncrementAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringIncrementFloatAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringIncrementFloatResult> StringIncrementFloatAsync(DataTypeContext context, StringIncrementFloatRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringIncrementFloatAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringIncrementExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringIncrementExResult> StringIncrementExAsync(DataTypeContext context, StringIncrementExRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringIncrementExAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringLcsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringLcsResult> StringLcsAsync(DataTypeContext context, StringLcsRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringLcsAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringDeleteIfAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StringDeleteIfAsync(DataTypeContext context, StringDeleteIfRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringDeleteIfAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStringEngine.StringDigestAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StringDigestResult> StringDigestAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StringDigestAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
