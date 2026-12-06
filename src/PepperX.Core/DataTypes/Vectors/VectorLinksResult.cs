namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>VLINKS</c> result.
    /// </summary>
    public sealed class VectorLinksResult
    {
        #region Public-Members

        /// <summary>
        /// False when the key or element is missing (nil reply).
        /// </summary>
        public bool Exists { get; set; } = false;

        /// <summary>
        /// Links per level, from the node's highest level down to 0.
        /// </summary>
        public List<List<VectorSimilarityItem>> Levels { get; set; } = new List<List<VectorSimilarityItem>>();

        #endregion
    }
}
