namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using PepperX.Core.DataTypes.Vectors;

    /// <summary>
    /// The module value Redis 8.12.1 writes for vector sets (<c>vectorset</c>), to and from the PepperX envelope.
    /// </summary>
    public static class RdbVectorSetModuleCodec
    {
        #region Public-Methods

        /// <summary>
        /// Encode an envelope as Redis's module value.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Module value.</returns>
        public static RdbModuleValue Encode(VectorSetEnvelope envelope)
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
        public static VectorSetEnvelope Decode(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            throw new RdbFormatException("Module type " + module.TypeName + " cannot be restored yet.");
        }

        #endregion
    }
}
