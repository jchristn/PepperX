namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.SET key path value [NX | XX] [FPHA type] [FORMAT f]</c>.
    /// </summary>
    public sealed class JsonSetRequest : DataTypeRequest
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
        /// The JSON text.
        /// </summary>
        public byte[] Value { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// NX or XX.
        /// </summary>
        public JsonSetConditionEnum Condition { get; set; } = JsonSetConditionEnum.None;

        /// <summary>
        /// <c>FPHA</c> float type, or null.
        /// </summary>
        public JsonFloatTypeEnum? FloatType { get; set; }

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
