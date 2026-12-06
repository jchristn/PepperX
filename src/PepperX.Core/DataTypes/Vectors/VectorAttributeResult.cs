namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>VGETATTR</c> result.
    /// </summary>
    public sealed class VectorAttributeResult
    {
        #region Public-Members

        /// <summary>
        /// Attributes, or null for a missing key, element, or attribute.
        /// </summary>
        public byte[]? Attributes { get; set; } = null;

        #endregion
    }
}
