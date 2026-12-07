namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Push elements one at a time onto one end (<c>LPUSH</c>, <c>RPUSH</c>, <c>LPUSHX</c>, <c>RPUSHX</c>).
    /// <c>LPUSH a b c</c> leaves <c>c</c> at the head.
    /// </summary>
    public sealed class ListPushRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// End to push onto.
        /// </summary>
        public ListEndEnum End { get; set; } = ListEndEnum.Left;

        /// <summary>
        /// Elements in argument order.
        /// </summary>
        public List<byte[]> Elements { get; set; } = new List<byte[]>();

        /// <summary>
        /// <c>*PUSHX</c>: push only when the list exists.
        /// </summary>
        public bool OnlyIfExists { get; set; }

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
