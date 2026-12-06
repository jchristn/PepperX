namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A module value in its annotated RDB form: the module type's 9-character name, its encoding version, and the
    /// items the module wrote. The Redis 8 type libraries turn these into their structures and back.
    /// </summary>
    public sealed class RdbModuleValue
    {
        #region Public-Members

        /// <summary>
        /// Module type name (for example <c>ReJSON-RL</c>, <c>MBbloom--</c>, <c>TSDB-TYPE</c>).
        /// </summary>
        public string TypeName { get; set; } = String.Empty;

        /// <summary>
        /// The module type's encoding version (0 to 1023).
        /// </summary>
        public int EncodingVersion { get; set; } = 0;

        /// <summary>
        /// Items, in order.
        /// </summary>
        public List<RdbModuleItem> Items { get; set; } = new List<RdbModuleItem>();

        #endregion
    }
}
