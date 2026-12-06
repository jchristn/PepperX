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
    /// Memory-mode operations for geospatial indexes (<see cref="IGeoEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryGeoOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryGeoOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IGeoEngine.GeoAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> GeoAddAsync(DataTypeContext context, GeoAddRequest request, CancellationToken token)
        {
            throw new NotImplementedException("GeoAddAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoPositionAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<GeoPositionResult> GeoPositionAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("GeoPositionAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoDistanceAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<GeoDistanceResult> GeoDistanceAsync(DataTypeContext context, GeoDistanceRequest request, CancellationToken token)
        {
            throw new NotImplementedException("GeoDistanceAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoHashAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<GeoHashResult> GeoHashAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("GeoHashAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoSearchAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<GeoSearchResult> GeoSearchAsync(DataTypeContext context, GeoSearchRequest request, CancellationToken token)
        {
            throw new NotImplementedException("GeoSearchAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IGeoEngine.GeoSearchStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> GeoSearchStoreAsync(DataTypeContext context, GeoSearchStoreRequest request, CancellationToken token)
        {
            throw new NotImplementedException("GeoSearchStoreAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
