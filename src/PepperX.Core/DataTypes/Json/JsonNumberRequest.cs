namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.NUMINCRBY</c>, <c>JSON.NUMMULTBY</c> and <c>JSON.NUMPOWBY</c>.
    /// </summary>
    public sealed class JsonNumberRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The path as given.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The operand text (parsed as JSON when a number is found).
        /// </summary>
        public byte[] Operand { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Operation.
        /// </summary>
        public JsonNumberOpEnum Operation { get; set; } = JsonNumberOpEnum.IncrBy;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
