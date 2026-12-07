namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.ARRPOP key [FORMAT f] [path [index]]</c>.
    /// </summary>
    public sealed class JsonArrPopRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The path as given, or null when omitted (the root, <c>.</c> in legacy form).
        /// </summary>
        public string? Path { get; set; }

        /// <summary>
        /// Index (-1 by default with a path, the last element without one).
        /// </summary>
        public long Index { get; set; } = -1;

        /// <summary>
        /// <c>FORMAT</c> (RESP3 only; <see cref="JsonReplyFormatEnum.Strings"/> by default).
        /// </summary>
        public JsonReplyFormatEnum Format { get; set; } = JsonReplyFormatEnum.Strings;

        /// <summary>
        /// True when <c>FORMAT</c> was given (an error on RESP2).
        /// </summary>
        public bool FormatGiven { get; set; }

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
