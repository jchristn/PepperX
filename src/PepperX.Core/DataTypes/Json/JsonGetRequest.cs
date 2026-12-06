namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.GET key [INDENT s] [NEWLINE s] [SPACE s] [FORMAT f] [path ...]</c>.
    /// </summary>
    public sealed class JsonGetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Paths in argument order (empty means the root, legacy form).
        /// </summary>
        public List<string> Paths { get; set; } = new List<string>();

        /// <summary>
        /// <c>INDENT</c> string, or null.
        /// </summary>
        public string? Indent { get; set; }

        /// <summary>
        /// <c>NEWLINE</c> string, or null.
        /// </summary>
        public string? Newline { get; set; }

        /// <summary>
        /// <c>SPACE</c> string, or null.
        /// </summary>
        public string? Space { get; set; }

        /// <summary>
        /// <c>FORMAT</c> (RESP3 only; <see cref="JsonReplyFormatEnum.String"/> by default).
        /// </summary>
        public JsonReplyFormatEnum Format { get; set; } = JsonReplyFormatEnum.String;

        /// <summary>
        /// True when <c>FORMAT</c> appeared before any path (and before any argument error): RedisJSON rejects that
        /// on RESP2 while parsing, so the operation checks it against the connection's protocol first.
        /// </summary>
        public bool FormatBeforePath { get; set; }

        /// <summary>
        /// An argument error found after the point where a RESP2 connection would already have failed on
        /// <c>FORMAT</c>; raised by the operation after the RESP2 check (null when the arguments are valid).
        /// </summary>
        public string? DeferredError { get; set; }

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
