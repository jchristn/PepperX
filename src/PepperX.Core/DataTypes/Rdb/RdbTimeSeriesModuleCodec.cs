namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using PepperX.Core.DataTypes.TimeSeries;

    /// <summary>
    /// The module value Redis 8.12.1 writes for time series (<c>TSDB-TYPE</c>), to and from the PepperX envelope.
    /// </summary>
    public static class RdbTimeSeriesModuleCodec
    {
        #region Public-Methods

        /// <summary>
        /// Encode an envelope as Redis's module value.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <param name="keyName">The key being dumped.</param>
        /// <returns>Module value.</returns>
        public static RdbModuleValue Encode(TimeSeriesEnvelope envelope, string keyName)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            throw new NotSupportedException("Not implemented yet (M11F-01).");
        }

        /// <summary>
        /// Decode Redis's module value.
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="RdbFormatException">The value does not load.</exception>
        public static TimeSeriesEnvelope Decode(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            throw new RdbFormatException("Module type " + module.TypeName + " cannot be restored yet.");
        }

        #endregion
    }
}
