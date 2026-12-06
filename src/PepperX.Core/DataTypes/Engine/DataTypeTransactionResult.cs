namespace PepperX.Core.DataTypes.Engine
{
    using System.Collections.Generic;

    /// <summary>
    /// The outcome of a transaction.
    /// </summary>
    public sealed class DataTypeTransactionResult
    {
        #region Public-Members

        /// <summary>
        /// False when a watched key changed and nothing ran (RESP replies a null array; REST
        /// <c>Executed: false</c>).
        /// </summary>
        public bool Executed { get; set; }

        /// <summary>
        /// One reply per entry when executed: a command's runtime error is an error reply in place, and the later
        /// commands still run (no rollback), as in Redis. Empty when not executed.
        /// </summary>
        public List<CommandReply> Replies { get; set; } = new List<CommandReply>();

        #endregion
    }
}
