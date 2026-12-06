namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Text lines (<c>BF.DEBUG</c>, an array; <c>CF.DEBUG</c>, one bulk string).
    /// </summary>
    public sealed class SketchTextResult
    {
        #region Public-Members

        /// <summary>
        /// Lines.
        /// </summary>
        public List<string> Lines { get; set; } = new List<string>();

        #endregion
    }
}
