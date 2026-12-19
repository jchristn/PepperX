namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Elements (<c>VRANDMEMBER</c>, <c>VRANGE</c>).
    /// </summary>
    public sealed class VectorElementsResult
    {
        #region Public-Members

        /// <summary>
        /// Elements in reply order.
        /// </summary>
        public List<byte[]> Elements
        {
            get
            {
                if (_Elements == null) _Elements = Draws == null ? new List<byte[]>() : Draws.ToList();
                return _Elements;
            }
            set
            {
                _Elements = value;
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// For a negative count, what was drawn. <see cref="Elements"/> then takes its items from here.
        /// </summary>
        internal RandomDraws<byte[]>? Draws { get; set; } = null;

        #endregion

        #region Private-Members

        private List<byte[]>? _Elements = null;

        #endregion
    }
}
